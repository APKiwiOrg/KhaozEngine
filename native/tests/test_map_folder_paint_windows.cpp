#include "map_painted_ground.hpp"
#include "map_painting_models.hpp"
#include "map_random_rows.hpp"
#include "map_window_comparison.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <numbers>
#include <ostream>
#include <set>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

constexpr double eighth_turn = std::numbers::pi / 4;

/// Sixteen by sixteen cells of ground in the lower corner of a slot.
constexpr level_patch ground_in(std::int32_t slot_x) { return {.slot_x = slot_x, .width = 16, .depth = 16}; }

/// A made-up map in both formats.
class painted_map {
  public:
    explicit painted_map(const std::vector<made_floor>& floors)
        : map_(with_floors(bare_river(), floors), place_.path, models_of("river")) {}
    painted_map(const std::vector<made_floor>& floors, const painting_models& models,
                const std::vector<model_seat>& houses, const std::vector<model_seat>& stands = {})
        : map_(models.with(with_floors(bare_river(), floors), houses, stands), place_.path, models.models()) {}

    [[nodiscard]] const both_formats& both() const noexcept { return map_; }

    /// The patches that a window of the folder holds.
    [[nodiscard]] std::set<std::string> held(const ground_box& box) const {
        std::set<std::string> names;
        const auto answer = acquire_scene(scene_manifest{}, map_.ten(), scope_of(box, scene_channels::all), {});
        REQUIRE(answer.scene);
        for (const auto& read : answer.scene->surface_view().reads)
            if (read.status == surface_patch_status::present)
                names.insert(text_of(place_of_patch(read.key)));
        return names;
    }
    /// Compares a window with format 9, in what it opens and in what it holds.
    tally compared(const ground_box& box) const {
        tally counts;
        window_comparison windows(map_, counts);
        static_cast<void>(windows.choice(box, scene_channels::all));
        windows.product(box);
        windows.count_crossed();
        return counts;
    }

  private:
    map_trace::scratch_folder place_;
    both_formats map_;
};

} // namespace

TEST_SUITE_BEGIN("map_folder_paint_windows");

TEST_CASE("paint behind a border is found by its row alone") {
    // The window searches the cell of the ground that begins at 63, and no cell of the paint.
    const painted_map map({{.id = "ground", .patches = {ground_in(1)}},
                           {.id = "wash",
                            .paints = "ground",
                            .patches = {{.slot_x = 3, .min_x = 61, .min_z = 40, .width = 1, .depth = 1}},
                            .cells_in_a_metre = 4}});
    const ground_box window{64.5, -14, 72.5, -6};
    CHECK(map.held(window).contains("wash/3/0"));
    static_cast<void>(map.compared(window));
}

TEST_CASE("a moved floor brings its paint into a window of the next square") {
    const painted_map map({{.id = "moved", .patches = {ground_in(0)}, .pose = effective_transform{124, 0, 32, 0, 1}},
                           {.id = "wash", .paints = "moved", .patches = {{.min_x = 6, .width = 2}}}});
    const ground_box window{130, 26, 134, 30};
    CHECK(map.held(window) == std::set<std::string>{"moved/0/0", "wash/0/0"});
    static_cast<void>(map.compared(window));
}

TEST_CASE("paint with a transform of its own is found through the turned floor under it") {
    const made_floor turned{
        .id = "turned", .patches = {ground_in(0)}, .pose = effective_transform{56, 0, 32, eighth_turn, 1}};
    const ground_box window{52, 28, 60, 36};
    SUBCASE("paint of the map") {
        const painted_map map({turned,
                               {.id = "wash",
                                .paints = "turned",
                                .patches = {{.width = 1, .depth = 1}},
                                .pose = effective_transform{65, 0, 32, 0, 1}}});
        CHECK(map.held(window).contains("wash/0/0"));
        static_cast<void>(map.compared(window));
    }
    const painting_models models("turned");
    SUBCASE("paint of a building") {
        const painted_map map({turned}, models, {{"house", 65, 32}});
        CHECK(map.held(window).contains("house/paint/0/0"));
        static_cast<void>(map.compared(window));
    }
    SUBCASE("paint of an object") {
        const painted_map map({turned}, models, {}, {{"stand", 65, 32}});
        const auto held = map.held(window);
        CHECK(std::ranges::any_of(held, [](const std::string& name) { return name.starts_with("stand/"); }));
        static_cast<void>(map.compared(window));
    }
}

TEST_CASE("a turned building paints still ground four of its cells beside a window") {
    const painted_map map({{.id = "ground", .patches = {{.min_x = 20, .width = 16, .depth = 16}}, .cell_metres = 2}},
                          painting_models("ground"), {{"house", 66.5, -6.25, 40 * std::numbers::pi / 180}});
    const ground_box window{51.9, -10.1, 56.1, -5.9};
    static_cast<void>(map.compared(window));
    CHECK(map.held(window).contains("house/paint/0/0"));
}

TEST_CASE("a folder does not open moved paint where only its own lattice lies") {
    // The paint and its floor stand in a square that this window reads too.
    const painted_map map({{.id = "moved", .patches = {ground_in(0)}, .pose = effective_transform{40, 0, 40, 0, 1}},
                           {.id = "plain", .patches = {ground_in(0)}},
                           {.id = "wash", .paints = "moved", .patches = {{}}}});
    const ground_box window{1, -3, 6, 3};
    const auto counts = map.compared(window);
    CHECK(counts.dropped_paint > 0);
    CHECK_FALSE(map.held(window).contains("wash/0/0"));
    CHECK(map.held({41, 35, 43, 38}).contains("wash/0/0"));
}

namespace {

/// Draws the floors, the paint, the buildings and the objects of a map.
class paint_dice {
  public:
    explicit paint_dice(std::uint64_t seed) : random_(seed) {}

    std::size_t below(std::uint64_t bound) { return static_cast<std::size_t>(random_.below(bound)); }
    /// From nothing up to one.
    double part() { return static_cast<double>(random_.below(4097)) / 4096; }
    double turn() {
        constexpr std::array turns{0.0, std::numbers::pi / 2, 0.5, 1.0, 2.25, eighth_turn};
        return turns.at(below(turns.size()));
    }
    std::int32_t cells() { return 1 + static_cast<std::int32_t>(below(2)); }

  private:
    map_random::random_bits random_;
};

struct drawn_map {
    std::vector<made_floor> floors;
    std::vector<model_seat> houses;
    std::vector<model_seat> stands;
};

/// A floor that stands still, two with a transform, and paint of every kind on them, around the corner of four squares.
drawn_map crowded_map(std::uint64_t seed) {
    paint_dice dice(seed);
    const auto metres = [&] { return 24 + 80 * dice.part(); };
    const auto pose = [&] {
        const auto x = metres(), z = metres(), yaw = dice.turn();
        return effective_transform{x, 0, z, yaw, dice.below(3) == 0 ? 1.5 : 1};
    };
    drawn_map made;
    made.floors.push_back({.id = "still", .patches = {ground_in(0), ground_in(1)}, .cell_metres = dice.cells()});
    for (const auto* name : {"first", "second"})
        made.floors.push_back({.id = name, .patches = {ground_in(0)}, .pose = pose(), .cell_metres = dice.cells()});
    for (int at = 0; at < 5; ++at) {
        made_floor paint{.id = "paint" + std::to_string(at),
                         .paints = made.floors.at(dice.below(3)).id,
                         .patches = {},
                         .cell_metres = dice.cells()};
        for (std::int32_t slot = 0; slot < 2; ++slot)
            paint.patches.push_back({.slot_x = slot,
                                     .min_x = dice.below(12),
                                     .min_z = dice.below(12),
                                     .width = 1 + dice.below(4),
                                     .depth = 1 + dice.below(4)});
        if (dice.below(2) == 0)
            paint.pose = pose();
        made.floors.push_back(std::move(paint));
    }
    const auto seat = [&](std::string name) {
        const auto x = metres(), z = metres();
        return model_seat{std::move(name), x, z, dice.turn()};
    };
    for (const auto* name : {"house-a", "house-b"})
        made.houses.push_back(seat(name));
    for (const auto* name : {"stand-a", "stand-b"})
        made.stands.push_back(seat(name));
    return made;
}

constexpr double wide_side = 96;
constexpr ground_box wide_window{-wide_side / 2, -wide_side / 2, wide_side / 2, wide_side / 2};

/// One floor in the middle of the wide window, and paint of every kind just too far from it for a folder.
drawn_map ring_of_paint(std::uint64_t seed) {
    paint_dice dice(seed);
    const auto pose = [&] {
        const auto away = wide_side * (1.1 + 0.15 * dice.part()), beside = wide_side * (0.6 * dice.part() - 0.3);
        const auto x = dice.below(2) == 0 ? away : -away;
        const auto yaw = dice.turn();
        return dice.below(2) == 0 ? effective_transform{x, 0, beside, yaw, 1}
                                  : effective_transform{beside, 0, x, yaw, 1};
    };
    const auto seat = [&](std::string name) {
        const auto placed = pose();
        return model_seat{std::move(name), placed.x, placed.z, placed.yaw_radians};
    };
    drawn_map made;
    const auto x = 20 * dice.part() - 10, z = 20 * dice.part() - 10, yaw = dice.turn();
    made.floors.push_back({.id = "first",
                           .patches = {ground_in(0)},
                           .pose = effective_transform{x, 0, z, yaw, 1},
                           .cell_metres = dice.cells()});
    for (const auto* part : {"-a", "-b", "-c", "-d"}) {
        made.floors.push_back({.id = std::string("paint") + part,
                               .paints = "first",
                               .patches = {{.width = 1, .depth = 1}},
                               .pose = pose()});
        made.houses.push_back(seat(std::string("house") + part));
        made.stands.push_back(seat(std::string("stand") + part));
    }
    return made;
}

} // namespace

TEST_CASE("windows of random map folders hold the paint of format 9") {
    const painting_models models("first");
    tally counts;
    for (std::uint64_t seed = 0; seed < 8; ++seed) {
        CAPTURE(seed);
        const auto made = crowded_map(seed);
        const painted_map map(made.floors, models, made.houses, made.stands);
        compare_map(map.both(), counts, 7);
    }
    MESSAGE(counts.windows << " windows, " << counts.products << " products, "
                           << counts.otherwise[box_cause::moved_paint]
                           << " in which format 9 opens paint where only its lattice lies, " << counts.dropped_paint
                           << " pieces of it dropped, " << counts.held_text());
    CHECK(counts.products > 0);
    CHECK(counts.dropped_paint > 0);
}

TEST_CASE("a folder lacks paint of format 9 only where three angles are crossed") {
    const painting_models models("first");
    tally counts;
    for (std::uint64_t seed = 0; seed < 24; ++seed) {
        CAPTURE(seed);
        const auto made = ring_of_paint(seed);
        const painted_map map(made.floors, models, made.houses, made.stands);
        counts.add(map.compared(wide_window));
    }
    for (const auto name : crossed_paint::names) {
        MESSAGE(counts.crossed[name] << " pieces of paint that " << name << " brings");
        CHECK(counts.crossed[name] > 0);
    }
}

TEST_SUITE_END();
