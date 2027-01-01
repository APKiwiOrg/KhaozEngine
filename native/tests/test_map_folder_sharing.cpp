#include "map_folder_copy.hpp"
#include "map_window_comparison.hpp"

#include "worlddata/map/folder_library.hpp"
#include "worlddata/map/folder_scene_loads.hpp"
#include "worlddata/map/folder_scene_source.hpp"

#include <doctest/doctest.h>

#include <array>
#include <barrier>
#include <cstddef>
#include <cstdint>
#include <exception>
#include <memory>
#include <optional>
#include <ostream>
#include <string>
#include <thread>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

std::shared_ptr<const folder_scene_source> open_source(const std::shared_ptr<const folder_library>& library) {
    auto opened = folder_scene_source::open(library, plenty);
    REQUIRE(std::holds_alternative<std::shared_ptr<const folder_scene_source>>(opened));
    return std::get<std::shared_ptr<const folder_scene_source>>(std::move(opened));
}

struct window_reply {
    std::optional<folder_fault> opening;
    folder_file file{};
    std::optional<file_ref> expected;
    scoped_scene_status status = scoped_scene_status::invalid;
    std::string finding;
    std::vector<std::string> rows;

    bool operator==(const window_reply&) const = default;
};

window_reply read_window(const std::shared_ptr<const folder_library>& library, const scene_scope& scope,
                         std::uint64_t limit) {
    const auto opened = folder_scene_source::open(library, limit);
    window_reply reply;
    if (const auto* failure = std::get_if<folder_failure>(&opened)) {
        reply.opening = failure->fault;
        reply.file = failure->file;
        reply.expected = failure->expected;
        return reply;
    }
    const auto& source = std::get<std::shared_ptr<const folder_scene_source>>(opened);
    const scene_manifest manifest;
    const auto made = acquire_scene(manifest, source, scope, {});
    reply.status = made.status;
    if (made.detail)
        reply.finding = whole_text(*made.detail);
    if (made.scene) {
        reply.rows = product_of(manifest, source, scope, made).lines;
        source->end_reading();
        if (const auto* ending = source->ended()) {
            reply.status = scoped_status(ending->status);
            if (ending->detail)
                reply.finding = whole_text(*ending->detail);
            reply.rows.clear();
        }
    }
    return reply;
}

void read_square(folder_scene_loads& window, square_place place) {
    static_cast<void>(window.settled([&](folder_scene_rows&) -> row_answer<bool> {
        if (window.reading().state(place) == square_state::not_loaded)
            return not_loaded{{place}};
        return true;
    }));
}

} // namespace

TEST_SUITE_BEGIN("map_folder_sharing");

TEST_CASE("shared windows agree with the whole map in sequence and on two threads") {
    const both_formats map("river");
    constexpr ground_box box{-8, -8, 16, 12};
    const auto library = std::make_shared<const folder_library>(map.folder, map.assets);
    const auto first = open_source(library);
    tally sequential;
    window_comparison comparison(map, sequential);
    comparison.product(box, scene_channels::all, first);
    const auto sources = first->files().files;
    const auto during = library->squares().counts().bytes;
    first->end_reading();
    REQUIRE(first->ended() == nullptr);
    CHECK(library->squares().counts().bytes < during);
    CHECK(first->files().files == sources);
    const auto second = open_source(library);
    CHECK(first->root() == second->root());
    comparison.product(box, scene_channels::all, second);
    second->end_reading();
    REQUIRE(second->ended() == nullptr);

    const auto parallel_library = std::make_shared<const folder_library>(map.folder, map.assets);
    const std::array overlap{open_source(parallel_library), open_source(parallel_library)};
    std::barrier ready(2);
    std::array<std::exception_ptr, 2> errors;
    const auto two_at_once = [&](std::size_t at) {
        ready.arrive_and_wait();
        try {
            tally counts;
            window_comparison parallel(map, counts);
            parallel.product(box, scene_channels::all, overlap[at]);
            overlap[at]->end_reading();
            CHECK(overlap[at]->ended() == nullptr);
        } catch (...) {
            errors[at] = std::current_exception();
        }
    };
    std::jthread peer(two_at_once, 1);
    two_at_once(0);
    peer.join();
    for (const auto& error : errors)
        if (error)
            std::rethrow_exception(error);
}

TEST_CASE("an overlapping window has the same admission and product at folder budget edges") {
    const both_formats map("river");
    const auto scope = scope_of({-8, -8, 16, 12}, scene_channels::all);
    const auto warm = std::make_shared<const folder_library>(map.folder, map.assets);
    const auto loads = std::make_shared<folder_scene_loads>(warm, plenty);
    const auto opening = loads->budget().peak();
    const auto neighbour = std::make_shared<const folder_scene_source>(loads);
    const scene_manifest manifest;
    const auto made = acquire_scene(manifest, neighbour, scope, {});
    REQUIRE(made.scene);
    const auto reference = product_of(manifest, neighbour, scope, made);
    REQUIRE_FALSE(reference.lines.empty());
    const auto preparing = loads->budget().peak();
    neighbour->end_reading();
    REQUIRE(neighbour->ended() == nullptr);
    const auto finishing = loads->budget().peak();
    REQUIRE(opening > 0);
    REQUIRE(preparing > opening);

    bool refused = false, completed = false;
    for (const auto limit :
         {opening - 1, opening, opening + 1, preparing - 1, preparing, finishing - 1, finishing, finishing + 1}) {
        CAPTURE(limit);
        const auto cold = std::make_shared<const folder_library>(map.folder, map.assets);
        const auto alone = read_window(cold, scope, limit);
        const auto beside = read_window(warm, scope, limit);
        CHECK(alone == beside);
        if (alone.rows.empty())
            refused = true;
        else {
            completed = true;
            CHECK(alone.rows == reference.lines);
        }
    }
    CHECK(refused);
    CHECK(completed);
}

TEST_CASE("ending a superseded window keeps its refusal private to that window") {
    const map_copy copy("river");
    const auto library = std::make_shared<const folder_library>(copy.place(), models_of("river"));
    const auto older = open_source(library);
    const auto scope = scope_of({-8, -8, 16, 12}, scene_channels::all);
    const auto original = acquire_scene(scene_manifest{}, older, scope, {});
    REQUIRE(original.scene);
    const auto start = copy.read("world.jsonl");
    copy.write({"world.jsonl", start + '\n'});
    older->end_reading();
    const auto* ending = older->ended();
    REQUIRE(ending != nullptr);
    CHECK(ending->status == scene_status::stale);
    CHECK(ending->detail.value_or(refusal(refusal_reason::out_of_memory)).reason ==
          refusal_reason::document_stale_window);

    copy.write({"world.jsonl", start});
    const auto other = open_source(library);
    const auto result = acquire_scene(scene_manifest{}, other, scope, {});
    REQUIRE(result.scene);
    other->end_reading();
    CHECK(other->ended() == nullptr);
    CHECK(older->ended() == ending);
}

TEST_CASE("a saved revision takes precedence over a load refusal with or without a cached page") {
    constexpr square_place square{0, -1};
    constexpr std::uint64_t little = 8'192;
    for (const bool tight : {false, true}) {
        CAPTURE(tight);
        const map_copy copy("yard");
        const auto models = models_of("yard");
        const auto shared = std::make_shared<const folder_library>(copy.place(), models);
        const auto alone = std::make_shared<const folder_library>(copy.place(), models);
        folder_scene_loads warm(shared, plenty), cold(alone, plenty);

        folder_budget neighbour_budget;
        const auto neighbour = shared->open(neighbour_budget);
        REQUIRE(std::holds_alternative<held_piece<opened_folder>>(neighbour));
        const auto& old = *std::get<held_piece<opened_folder>>(neighbour);
        const auto region = shared->squares().region(old, region_of(square), neighbour_budget);
        REQUIRE(std::holds_alternative<held_piece<region_page>>(region));
        REQUIRE(std::get<held_piece<region_page>>(region));

        copy.edit("pieces/s_0_-1.things.jsonl", {R"("tower")", R"("spire")"});
        for (auto* window : {&cold, &warm}) {
            CAPTURE(window == &warm);
            auto& budget = window->budget();
            REQUIRE(budget.left() > little);
            const budget_room withheld(budget, tight ? budget.left() - little : 0);
            const auto read = [&] {
                static_cast<void>(window->settled([&](folder_scene_rows&) -> row_answer<bool> {
                    if (window->reading().state(square) == square_state::not_loaded)
                        return not_loaded{{square}};
                    return true;
                }));
            };
            CHECK_THROWS_AS(read(), scene_refused);
            const auto* ending = window->ended();
            REQUIRE(ending != nullptr);
            CHECK(ending->status == scene_status::stale);
            REQUIRE(ending->detail.has_value());
            const auto detail = ending->detail.value_or(refusal(refusal_reason::out_of_memory));
            CHECK(detail.reason == refusal_reason::document_stale_window);
            CHECK(detail.path().view() == "world.jsonl");
        }
    }
}

TEST_CASE("two windows use one decoded floor and each drops its source charge") {
    constexpr square_place square{-1, -1};
    const auto library = std::make_shared<const folder_library>("fixtures/map/format-10/yard", models_of("yard"));
    {
        folder_scene_loads first(library, plenty), second(library, plenty);
        read_square(first, square);
        const auto sources = first.files().files;
        const auto raw = library->squares().counts();
        const auto* decoded = first.rows().ground(square);
        REQUIRE(decoded != nullptr);
        REQUIRE_FALSE(decoded->floors.empty());
        const auto files_left = library->squares().counts();
        CHECK(files_left.bytes < raw.bytes);
        CHECK(first.files().files == sources);

        read_square(second, square);
        CHECK(library->squares().counts() == files_left);
        const auto* peer = second.rows().ground(square);
        REQUIRE(peer != nullptr);
        REQUIRE_FALSE(peer->floors.empty());
        const auto* floor = &decoded->floors.front();
        CHECK(floor == &peer->floors.front());
        CHECK(first.rows().own_square(*floor) == square);
        CHECK(second.rows().own_square(*floor) == square);
        CHECK(first.held_bytes() == second.held_bytes());
        CHECK(first.budget().peak() == second.budget().peak());
        CHECK(library->squares().decoded_counts().read == 1);
    }
    CHECK(library->squares().decoded_counts().pieces == 0);
    CHECK(library->squares().decoded_counts().bytes == 0);
}

TEST_CASE("changing a things file replaces the decoded floor even with identical ground bytes") {
    constexpr square_place square{-1, -1};
    const map_copy copy("yard");
    const auto library = std::make_shared<const folder_library>(copy.place(), models_of("yard"));
    folder_scene_loads first(library, plenty);
    read_square(first, square);
    const auto* before = first.rows().ground(square);
    REQUIRE(before != nullptr);
    REQUIRE_FALSE(before->floors.empty());

    copy.edit("pieces/s_-1_-1.things.jsonl",
              {R"("cellUnitMetres":{"numerator":1,)", R"("cellUnitMetres":{"numerator":2,)"});
    folder_scene_loads second(library, plenty);
    read_square(second, square);
    const auto* after = second.rows().ground(square);
    REQUIRE(after != nullptr);
    REQUIRE_FALSE(after->floors.empty());
    CHECK(before->floors.front().ground.frame.lattice.cell_unit_metres.numerator == 1);
    CHECK(after->floors.front().ground.frame.lattice.cell_unit_metres.numerator == 2);
    CHECK(library->squares().decoded_counts().pieces == 2);
}

TEST_CASE("a saved revision takes precedence over a decoded square budget refusal") {
    constexpr square_place square{-1, -1};
    for (const bool saved : {false, true}) {
        CAPTURE(saved);
        const map_copy copy("yard");
        const auto models = models_of("yard");
        const auto shared = std::make_shared<const folder_library>(copy.place(), models);
        const auto alone = std::make_shared<const folder_library>(copy.place(), models);
        folder_scene_loads neighbour(shared, plenty), cold(alone, plenty), warm(shared, plenty);
        read_square(neighbour, square);
        REQUIRE(neighbour.rows().ground(square) != nullptr);
        read_square(cold, square);
        read_square(warm, square);
        if (saved)
            copy.edit("pieces/s_0_-1.things.jsonl", {R"("tower")", R"("spire")"});

        for (auto* window : {&cold, &warm}) {
            auto& budget = window->budget();
            constexpr std::uint64_t little = 8'192;
            REQUIRE(budget.left() > little);
            const budget_room withheld(budget, budget.left() - little);
            const auto decode = [&] {
                static_cast<void>(window->settled(
                    [&](folder_scene_rows& rows) -> row_answer<const square_ground*> { return rows.ground(square); }));
            };
            CHECK_THROWS_AS(decode(), scene_refused);
            const auto* ending = window->ended();
            REQUIRE(ending != nullptr);
            CHECK(ending->status == (saved ? scene_status::stale : scene_status::capacity_exceeded));
            REQUIRE(ending->detail.has_value());
            const auto detail = ending->detail.value_or(refusal(refusal_reason::out_of_memory));
            CHECK(detail.path().view() == "world.jsonl");
        }
    }
}

TEST_CASE("a later square refuses the same duplicate number in a cold and a warm window") {
    constexpr square_place first{-1, -1}, later{0, -1};
    const map_copy copy("yard");
    copy.edit("pieces/s_-1_-1.things.jsonl", {R"("numericId":"117")", R"("numericId":"116")"});
    const folder_library library(copy.place(), models_of("yard"));
    folder_budget root_budget;
    const auto opened = library.open(root_budget);
    REQUIRE(std::holds_alternative<held_piece<opened_folder>>(opened));
    const auto& map = *std::get<held_piece<opened_folder>>(opened);
    folder_budget cold_budget, warm_budget;
    folder_squares cold(map, library.squares(), cold_budget), warm(map, library.squares(), warm_budget);
    const auto later_number = [&](folder_squares& squares) {
        REQUIRE_FALSE(squares.load(first).has_value());
        REQUIRE_FALSE(squares.check_numbers().has_value());
        REQUIRE_FALSE(squares.load(later).has_value());
        const auto duplicate = squares.check_numbers();
        REQUIRE(duplicate.has_value());
        CHECK(duplicate->fault == folder_fault::number_refused);
        CHECK(duplicate->number == 116);
        return duplicate->file;
    };
    const auto cold_file = later_number(cold);
    CHECK(later_number(warm) == cold_file);
}

TEST_SUITE_END();
