#include "counted_allocations.hpp"
#include "map_both_formats.hpp"
#include "map_window_product.hpp"

#include "worlddata/map/folder_library.hpp"
#include "worlddata/map/folder_scene_loads.hpp"
#include "worlddata/map/folder_scene_source.hpp"

#include <doctest/doctest.h>

#include <barrier>
#include <cstddef>
#include <cstdint>
#include <exception>
#include <fstream>
#include <memory>
#include <optional>
#include <ostream>
#include <string>
#include <thread>
#include <utility>
#include <variant>
#include <vector>

namespace {

namespace counted = khaoz::test;
using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

struct finished_window {
    std::shared_ptr<const folder_scene_source> source;
    scene_acquisition_result acquired;
};

finished_window prepared(const std::shared_ptr<const folder_library>& library, const scene_scope& scope) {
    auto opened = folder_scene_source::open(library, plenty);
    REQUIRE(std::holds_alternative<std::shared_ptr<const folder_scene_source>>(opened));
    auto source = std::get<std::shared_ptr<const folder_scene_source>>(std::move(opened));
    auto acquired = acquire_scene(scene_manifest{}, source, scope, {});
    REQUIRE(acquired.scene);
    return {std::move(source), std::move(acquired)};
}

std::vector<std::string> product(const finished_window& value, const scene_scope& scope) {
    return product_of(scene_manifest{}, value.source, scope, value.acquired).lines;
}

enum class failed_window : std::uint8_t { damage, budget, memory };

scoped_scene_status request_that_ends(folder_scene_loads& loads, failed_window stop, square_place damaged) {
    if (stop == failed_window::damage) {
        try {
            static_cast<void>(loads.settled([&](folder_scene_rows&) -> row_answer<bool> {
                if (loads.reading().state(damaged) == square_state::not_loaded)
                    return not_loaded{{damaged}};
                return true;
            }));
        } catch (const scene_refused& ended) {
            return scoped_status(ended.status);
        }
        return scoped_scene_status::invalid;
    }
    if (stop == failed_window::budget) {
        const budget_room fill(loads.budget(), loads.budget().left());
        loads.end();
    } else {
        counted::fail_allocation_after(0);
        loads.end();
        const auto failed = !counted::allocation_failure_pending();
        counted::cancel_allocation_failure();
        CHECK(failed);
    }
    const auto* ending = loads.ended();
    return ending != nullptr ? scoped_status(ending->status) : scoped_scene_status::invalid;
}

} // namespace

TEST_SUITE_BEGIN("map_folder_library_memory");

TEST_CASE("an overlapping window finishes when its peer ends for damage budget or memory") {
    constexpr square_place damaged{4, 4};
    constexpr scene_box box{-8, -64, -8, 16, 64, 12};
    const auto scope = scope_of({-8, -8, 16, 12});
    const map_trace::scratch_folder scratch;
    const wide_ground made(scratch.path, {{-2, -2}, damaged}, wide_form::strips);
    const auto models = models_of("river");
    const auto alone_library = std::make_shared<const folder_library>(made.ten(), models);
    const auto alone = prepared(alone_library, scope);
    const auto expected = product(alone, scope);
    REQUIRE_FALSE(expected.empty());
    const auto file = folder_path({folder_kind::ground, damaged});
    REQUIRE(file.has_value());
    std::ofstream(scratch.path / "ten" / file.value_or(""), std::ios::binary | std::ios::trunc) << "damaged";

    struct reason_case {
        failed_window mode;
        scoped_scene_status status;
    };
    constexpr std::array failures{reason_case{failed_window::damage, scoped_scene_status::corrupt},
                                  reason_case{failed_window::budget, scoped_scene_status::capacity_exceeded},
                                  reason_case{failed_window::memory, scoped_scene_status::out_of_memory}};
    for (const auto [mode, status] : failures) {
        CAPTURE(static_cast<int>(mode));
        const auto library = std::make_shared<const folder_library>(made.ten(), models);
        const auto healthy_loads = std::make_shared<folder_scene_loads>(library, plenty);
        const auto healthy_source = std::make_shared<const folder_scene_source>(healthy_loads);
        folder_scene_loads peer(library, plenty);
        std::barrier start(2);
        scoped_scene_status refused = scoped_scene_status::invalid;
        std::exception_ptr error;
        std::jthread other([&] {
            start.arrive_and_wait();
            try {
                peer.prepare_once(box);
                refused = request_that_ends(peer, mode, damaged);
            } catch (...) {
                error = std::current_exception();
            }
        });
        start.arrive_and_wait();
        auto acquired = acquire_scene(scene_manifest{}, healthy_source, scope, {});
        other.join();
        if (error)
            std::rethrow_exception(error);
        CHECK(refused == status);
        REQUIRE(acquired.scene);
        const finished_window healthy{healthy_source, std::move(acquired)};
        CHECK(product(healthy, scope) == expected);
        healthy.source->end_reading();
        CHECK(healthy.source->ended() == nullptr);
    }
}

TEST_CASE("each failed allocation of a second window leaves the first window whole") {
    const auto library = std::make_shared<const folder_library>("fixtures/map/format-10/river", models_of("river"));
    const auto scope = scope_of({-16, -16, -14, -14});
    const auto first = prepared(library, scope);
    const auto expected = product(first, scope);
    REQUIRE_FALSE(expected.empty());
    first.source->end_reading();
    REQUIRE(first.source->ended() == nullptr);
    const auto charged = first.source->held_bytes();
    const auto files = first.source->files().files;

    constexpr std::size_t allocation_limit = 20'000;
    bool fully_read = false, refused = false;
    for (std::size_t allowed = 0; allowed < allocation_limit; ++allowed) {
        counted::fail_allocation_after(allowed);
        const auto opened = folder_scene_source::open(library, plenty);
        finished_window later;
        if (const auto* opened_source = std::get_if<std::shared_ptr<const folder_scene_source>>(&opened)) {
            later.source = *opened_source;
            later.acquired = acquire_scene(scene_manifest{}, later.source, scope, {});
            if (later.acquired.scene)
                later.source->end_reading();
        }
        const auto failed = !counted::allocation_failure_pending();
        counted::cancel_allocation_failure();
        CAPTURE(allowed);
        CHECK(first.source->held_bytes() == charged);
        REQUIRE(first.source->ended() == nullptr);
        if (const auto* failure = std::get_if<folder_failure>(&opened)) {
            CHECK(failure->fault == folder_fault::out_of_memory);
            refused = true;
        } else if (const auto* ending = later.source->ended()) {
            CHECK(ending->status == scene_status::out_of_memory);
            refused = true;
        } else if (!later.acquired.scene) {
            CHECK(later.acquired.status == scoped_scene_status::out_of_memory);
            refused = true;
        } else {
            CHECK(product(later, scope) == expected);
        }
        if (!failed) {
            fully_read = later.acquired.scene != nullptr && later.source->ended() == nullptr;
            break;
        }
    }
    CHECK(refused);
    CHECK(fully_read);
    CHECK(first.source->files().files == files);
    CHECK(product(first, scope) == expected);
}

TEST_SUITE_END();
