#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_both_formats.hpp"
#include "map_window_product.hpp"

#include "worlddata/map/folder_library.hpp"
#include "worlddata/map/folder_scene_loads.hpp"
#include "worlddata/map/folder_scene_source.hpp"

#include <doctest/doctest.h>

#include <array>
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
    if (stop != failed_window::memory) {
        std::optional<budget_room> fill;
        if (stop == failed_window::budget)
            fill.emplace(loads.budget(), loads.budget().left());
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
    counted::fail_allocation_after(0);
    loads.end();
    const auto failed = !counted::allocation_failure_pending();
    counted::cancel_allocation_failure();
    CHECK(failed);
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

TEST_CASE("a failed ground decode leaves no square for the next window") {
    constexpr square_place square{-1, -1};
    const auto library = std::make_shared<const folder_library>("fixtures/map/format-10/yard", models_of("yard"));
    const auto prepare = [&](folder_scene_loads& window) {
        static_cast<void>(window.settled([&](folder_scene_rows&) -> row_answer<bool> {
            if (window.reading().state(square) == square_state::not_loaded)
                return not_loaded{{square}};
            return true;
        }));
    };

    std::unique_ptr<folder_scene_loads> first;
    counted::fail_each_allocation(
        [&] {
            first = std::make_unique<folder_scene_loads>(library, plenty);
            prepare(*first);
        },
        [&] {
            const square_ground* ground = nullptr;
            try {
                ground = first->settled(
                    [&](folder_scene_rows& rows) -> row_answer<const square_ground*> { return rows.ground(square); });
            } catch (const scene_refused& failure) {
                CHECK(failure.status == scene_status::out_of_memory);
                CHECK(library->squares().decoded_counts().pieces == 0);
                return true;
            }
            REQUIRE(ground != nullptr);
            REQUIRE_FALSE(ground->floors.empty());
            return false;
        });
    first.reset();
    CHECK(library->squares().decoded_counts().pieces == 0);
    folder_scene_loads peer(library, plenty);
    prepare(peer);
    const auto* ground = peer.rows().ground(square);
    REQUIRE(ground != nullptr);
    REQUIRE_FALSE(ground->floors.empty());
    CHECK(ground->floors.front().ground.id == "ledge");
    CHECK(library->squares().decoded_counts().pieces == 1);
}

TEST_CASE("two windows decoding the same ground at once keep one complete square") {
    constexpr square_place place{-1, -1};
    const auto library = std::make_shared<const folder_library>("fixtures/map/format-10/yard", models_of("yard"));
    const auto& store = library->squares();
    folder_budget reading;
    const auto opened = library->open(reading);
    REQUIRE(std::holds_alternative<held_piece<opened_folder>>(opened));
    const auto& map = *std::get<held_piece<opened_folder>>(opened);
    const auto page = store.region(map, region_of(place), reading);
    REQUIRE(std::holds_alternative<held_piece<region_page>>(page));
    REQUIRE(std::get<held_piece<region_page>>(page));
    const auto* entry = std::get<held_piece<region_page>>(page)->square(place);
    REQUIRE(entry != nullptr);

    const auto files = store.ground(map, *entry, reading);
    const auto things = store.things(map, *entry, reading);
    REQUIRE(std::holds_alternative<held_piece<ground_piece>>(files));
    REQUIRE(std::holds_alternative<held_piece<things_piece>>(things));
    const auto& raw_ground = std::get<held_piece<ground_piece>>(files);
    const auto& raw_things = std::get<held_piece<things_piece>>(things);
    folder_scene_loads first(library, plenty), second(library, plenty);
    std::array<held_piece<square_ground>, 2> grounds;
    std::array<std::exception_ptr, 2> errors;
    std::barrier together(2);
    const auto decode = [&](folder_scene_loads& window, std::size_t at) {
        try {
            grounds[at] = store.decoded_ground(window.map(), *entry, window.budget(), [&](folder_budget& own) {
                together.arrive_and_wait();
                auto result = decode_square_ground(place, raw_things.get(), raw_ground.get(), map.form(),
                                                   window.rows().settings_floors(), own);
                result.source_cost = raw_ground.cost();
                return result;
            });
        } catch (...) {
            errors[at] = std::current_exception();
        }
    };
    std::jthread peer([&] { decode(second, 1); });
    decode(first, 0);
    peer.join();
    for (const auto& error : errors)
        if (error)
            std::rethrow_exception(error);
    REQUIRE(grounds.front());
    CHECK(grounds.front().get() == grounds.back().get());
    CHECK(store.decoded_counts().read == 2);
    CHECK(store.decoded_counts().read_twice == 1);
    CHECK(store.decoded_counts().pieces == 1);
    CHECK(first.held_bytes() == second.held_bytes());
}

TEST_SUITE_END();
