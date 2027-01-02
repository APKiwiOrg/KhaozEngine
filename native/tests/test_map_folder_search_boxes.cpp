#include "map_folder_fixture.hpp"
#include "map_random_rows.hpp"

#include "worlddata/map/composed_source.hpp"
#include "worlddata/map/folder_areas.hpp"
#include "worlddata/map/resource_pose.hpp"
#include "worlddata/map/search_margin.hpp"
#include "worlddata/map/surface_ranges.hpp"
#include "worlddata/map/surface_scope.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <charconv>
#include <cmath>
#include <cstdint>
#include <limits>
#include <numbers>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <system_error>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

constexpr auto infinity = std::numeric_limits<double>::infinity();

/// The numbers of the margin in section 5 of the format text, in their order.
struct format_margin {
    double posed_paint_cells;
    double cells;
    double least;
    double steps;
    double step;
};

std::vector<double> numbers_behind(std::string_view text, std::string_view line) {
    const auto at = text.find(line);
    REQUIRE(at != std::string_view::npos);
    REQUIRE(text.find(line, at + 1) == std::string_view::npos);
    std::vector<double> numbers;
    for (const auto word : split(text.substr(at, text.find('\n', at) - at), ' ')) {
        const auto digit = word.find_first_of("0123456789");
        if (digit == std::string_view::npos)
            continue;
        std::int64_t value = 0;
        const auto read = std::from_chars(word.data() + digit, word.data() + word.size(), value);
        REQUIRE(read.ec == std::errc{});
        numbers.push_back(static_cast<double>(value));
    }
    return numbers;
}

format_margin margin_of_the_text() {
    const auto text = read_bytes("docs/MAP-FOLDER-FORMAT.md");
    const auto cells = numbers_behind(text, "cells  = ");
    const auto margin = numbers_behind(text, "margin = max(");
    REQUIRE(cells.size() == 2);
    REQUIRE(margin.size() == 3);
    return {cells[0], cells[1], margin[0], margin[1], margin[2]};
}

/// A patch of four by three cells in the slot (x, z).
surface_patch_view patch_in(std::int64_t x, std::int64_t z) {
    surface_patch_view patch{};
    patch.key = {"floor", x, z};
    patch.rectangle = {8, 16, 4, 3};
    return patch;
}

lattice_frame frame_of(std::int32_t cell_numerator, std::int32_t cell_denominator) {
    lattice_frame frame{};
    frame.cell_unit_metres = {cell_numerator, cell_denominator};
    frame.height_unit_metres = {1, 100};
    return frame;
}

/// Whether a number of whole centimetres is not below a length, in exact numbers.
bool covers(std::int64_t centimetres, double metres) {
    return std::fma(metres, 100.0, -static_cast<double>(centimetres)) <= 0;
}

/// A floor with one patch, moved so that the patch lies around (64, -64).
struct placed_floor {
    surface_patch_view patch;
    lattice_frame frame;
    effective_transform pose;
    double cell;
};

placed_floor floor_at(const khaoz::fp::FpScope& scope, patch_key_view key, lattice_unit unit, row_direction rows,
                      const effective_transform& turned) {
    placed_floor floor{{}, frame_of(unit.numerator, unit.denominator), turned, 0};
    floor.patch.key = key;
    floor.patch.rectangle = {4, 8, 4, 3};
    floor.frame.rows = rows;
    floor.cell = static_cast<double>(unit.numerator) / static_cast<double>(unit.denominator) * turned.scale;
    const auto middle = [](std::int64_t slot, double cells) { return static_cast<double>(slot) * 64 + cells; };
    const auto x = middle(key.slot_x, 6) * floor.cell;
    const auto z = middle(key.slot_z, 9.5) * floor.cell * (rows == row_direction::negative_z ? -1 : 1);
    const auto [sine, cosine] = yaw_sin_cos(scope, turned.yaw_radians);
    floor.pose.x = 64 - (cosine * x + sine * z);
    floor.pose.z = -64 - (-sine * x + cosine * z);
    return floor;
}

space_scope window_over(float_xz minimum, float_xz maximum) {
    space_scope window{};
    window.minimum = minimum;
    window.maximum = maximum;
    return window;
}

/// Whether the search of format 9 finds the patch from this window.
bool finds(const space_scope& window, const placed_floor& floor) {
    const auto& pose = floor.pose;
    const auto local = composed_local_scope(window, {pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale});
    REQUIRE(std::holds_alternative<space_scope>(local));
    membership_rect rectangle{};
    surface_slot_rect searched{}, cells{};
    REQUIRE(scope_rectangle(std::get<space_scope>(local), rectangle) == exact_status::ok);
    REQUIRE(window_cells(rectangle, {floor.frame, 0}, searched) == exact_status::ok);
    REQUIRE(patch_cells(floor.patch, cells) == exact_status::ok);
    return searched.overlaps(cells);
}

/// Whether a window that looks for rows meets this one.
bool meets(const space_scope& window, const placed_floor& floor, const reach_area& row) {
    const scene_box box{window.minimum.x, 0, window.minimum.z, window.maximum.x, 0, window.maximum.z};
    const auto more = is_turned(floor.pose) ? turned_reach(box) : 0;
    const auto metres = [&](std::size_t side) { return static_cast<double>(row.box.at(side)) / 100; };
    return box.max_x + more >= metres(0) && box.max_z + more >= metres(1) && box.min_x - more <= metres(2) &&
           box.min_z - more <= metres(3);
}

} // namespace

TEST_SUITE_BEGIN("map_folder_search_boxes");

TEST_CASE("a floor in a square is found as far away as the format text says, and no search goes further") {
    const auto text = margin_of_the_text();
    const khaoz::fp::FpScope scope;
    constexpr std::array<std::optional<effective_transform>, 5> poses{
        std::nullopt, effective_transform{3, 0, -7, 0, 1}, effective_transform{3, 0, -7, 0.371, 1.2},
        effective_transform{-1e5, 0, 40, 1.5, 256}, effective_transform{0, 0, 0, -2, 0.01}};
    for (const auto& pose : poses)
        for (const auto cell : {std::array<std::int32_t, 2>{1, 1}, {1, 4}, {16, 1}, {3, 7}})
            for (const std::int64_t slot : {0, -1, 5, 8'192, -2'097'152}) {
                CAPTURE(pose.has_value());
                CAPTURE(cell[0]);
                CAPTURE(slot);
                const auto frame = frame_of(cell[0], cell[1]);
                const auto patch = patch_in(slot, 2);
                const auto metres = static_cast<double>(cell[0]) / static_cast<double>(cell[1]);
                const auto scale = pose.value_or(effective_transform{0, 0, 0, 0, 1}).scale;
                const auto size = metres * scale;
                const auto far = pose ? std::max(std::abs(static_cast<double>(slot) * 64 + 8),
                                                 std::max(std::abs(static_cast<double>(slot) * 64 + 12), 147.0))
                                      : 0;
                const auto box = widened_box(points_of(patch, frame, pose));
                for (const bool posed_paint : {false, true}) {
                    if (posed_paint && !pose)
                        continue;
                    CAPTURE(posed_paint);
                    const auto cells = posed_paint ? text.posed_paint_cells : text.cells;
                    const auto margin = std::max(text.least, text.steps * far * size / text.step) + cells * size;
                    const auto searched = posed_paint ? search_margin::posed_paint_cells : search_margin::turned_cells;
                    CHECK(search_reach(scope, {metres, scale, far, searched}) <= margin);

                    const auto found =
                        search_area(scope, patch, frame, pose, {.painted_cell = size, .cells = searched});
                    CHECK(covers(-found.box[0], -std::nextafter(box.min_x - margin, -infinity)));
                    CHECK(covers(-found.box[1], -std::nextafter(box.min_z - margin, -infinity)));
                    CHECK(covers(found.box[2], std::nextafter(box.max_x + margin, infinity)));
                    CHECK(covers(found.box[3], std::nextafter(box.max_z + margin, infinity)));
                    // One centimetre less on any side would cut something off.
                    CHECK_FALSE(covers(-found.box[0] - 1, -std::nextafter(box.min_x - margin, -infinity)));
                    CHECK_FALSE(covers(found.box[3] - 1, std::nextafter(box.max_z + margin, infinity)));
                }
            }
}

TEST_CASE("paint reach covers windows sharing a world cell with the paint") {
    const khaoz::fp::FpScope scope;
    const auto painter = floor_at(scope, {"fine-paint", 0, 0}, {1, 4}, row_direction::positive_z, {0, 0, 0, 0, 1});
    const auto paint = widened_box(points_of(painter.patch, painter.frame, painter.pose));
    map_random::random_bits random(4872);
    const auto offset = [&] { return static_cast<std::int32_t>(random.below(257)) - 128; };
    std::size_t covered = 0, outside = 0;
    for (const double cell : {0.25, 1.0, 4.0, 16.0}) {
        const auto row = search_area(scope, painter.patch, painter.frame, painter.pose, {.painted_cell = cell});
        const auto grid_cell = [cell](double at) { return std::floor(at / cell); };
        const auto touches_same_cell = [&](double a0, double a1, double b0, double b1) {
            return grid_cell(a0) <= grid_cell(b1) && grid_cell(b0) <= grid_cell(a1);
        };
        for (std::size_t sample = 0; sample < 192; ++sample) {
            const auto x = static_cast<float>(64 + cell * offset() / 32);
            const auto z = static_cast<float>(-64 + cell * offset() / 32);
            const auto length = static_cast<float>(cell * 0.125);
            const auto window = window_over({x, z}, {x + length, z + length});
            if (touches_same_cell(x, x + length, paint.min_x, paint.max_x) &&
                touches_same_cell(z, z + length, paint.min_z, paint.max_z)) {
                ++covered;
                CAPTURE(cell);
                CAPTURE(x);
                CAPTURE(z);
                CHECK(meets(window, painter, row));
            }
            outside += !meets(window, painter, row) ? 1U : 0U;
        }
    }
    CHECK(covered > 0);
    CHECK(outside > 0);
}

TEST_CASE("the edge of a search box that lies one step of a float beside a border reaches the square behind it") {
    const khaoz::fp::FpScope scope;
    const auto frame = frame_of(1, 1);
    const auto patch = patch_in(0, 0);
    const auto edge_at = [&](double x) { return search_area(scope, patch, frame, effective_transform{x, 0, 0, 0, 1}); };
    // The patch ends at 12 m, and the margin with the box of a moved thing is a little more than 4 m.
    double low = 47, high = 49;
    while (std::nextafter(low, high) < high) {
        const auto middle = low + (high - low) / 2;
        (edge_at(middle).box[2] < 6'400 ? low : high) = middle;
    }
    CHECK(edge_at(low).box[2] == 6'399);
    CHECK(edge_at(low).last.x == 0);
    CHECK(edge_at(high).box[2] == 6'400);
    CHECK(edge_at(high).last.x == 1);

    // The same for a lower edge that comes to a border from above.
    low = 59, high = 61;
    while (std::nextafter(low, high) < high) {
        const auto middle = low + (high - low) / 2;
        (edge_at(middle).box[0] <= 6'400 ? low : high) = middle;
    }
    CHECK(edge_at(low).box[0] == 6'400);
    CHECK(edge_at(low).first.x == 0);
    CHECK(edge_at(high).box[0] == 6'401);
    CHECK(edge_at(high).first.x == 1);
}

TEST_CASE("every window that finds a patch meets its row") {
    const khaoz::fp::FpScope scope;
    struct searched_case {
        patch_key_view key;
        lattice_unit cell;
        double scale;
    };
    const std::array<searched_case, 4> cases{{{{"floor", 0, 0}, {3, 7}, 256},
                                              {{"floor", 1, -1}, {1, 3}, 1.25},
                                              {{"floor", 32'768, -32'768}, {7, 11}, 0.9},
                                              {{"floor", -2'097'152, 2'097'152}, {3, 7}, 0.01}}};
    constexpr auto far = std::numeric_limits<float>::infinity();
    std::size_t found = 0, tried = 0;
    for (const auto rows : {row_direction::positive_z, row_direction::negative_z})
        for (const auto yaw : {0.0, 1e-6, std::numbers::pi / 4, -std::numbers::pi / 4, 2.36})
            for (const auto& one : cases) {
                const auto floor = floor_at(scope, one.key, one.cell, rows, {0, 0, 0, yaw, one.scale});
                const auto row = search_area(scope, floor.patch, floor.frame, floor.pose);
                const auto box = widened_box(points_of(floor.patch, floor.frame, floor.pose));
                // A wall of a window, this many cells outside of the patch, and one float step to both sides of it.
                for (const auto cells : {-1, 0, 1, 2, 3})
                    for (const auto length : {0.0F, 64.0F, 4096.0F})
                        for (const auto toward : {0.0F, far, -far}) {
                            const auto edge = [&](double side, double away) {
                                const auto at = static_cast<float>(side + away * cells * floor.cell);
                                return toward == 0 ? at : std::nextafter(at, toward);
                            };
                            const auto west = edge(box.min_x, -1), east = edge(box.max_x, 1);
                            const auto north = edge(box.min_z, -1), south = edge(box.max_z, 1);
                            const auto half = length / 2;
                            for (const auto& window : {window_over({west - length, -64 - half}, {west, -64 + half}),
                                                       window_over({east, -64 - half}, {east + length, -64 + half}),
                                                       window_over({64 - half, north - length}, {64 + half, north}),
                                                       window_over({64 - half, south}, {64 + half, south + length})}) {
                                ++tried;
                                if (!finds(window, floor))
                                    continue;
                                ++found;
                                CAPTURE(yaw);
                                CAPTURE(one.scale);
                                CAPTURE(cells);
                                CAPTURE(length);
                                CHECK(meets(window, floor, row));
                            }
                        }
            }
    CHECK(tried == 7'200);
    CHECK(found > tried / 4);
    CHECK(found < tried);
}

TEST_CASE("a long window finds a turned floor far beside it") {
    const khaoz::fp::FpScope scope;
    placed_floor floor{patch_in(0, 0), frame_of(1, 1), {100, 0, 0, std::numbers::pi / 4, 1}, 1};
    floor.patch.rectangle = {0, 0, 1, 1};
    const auto row = search_area(scope, floor.patch, floor.frame, floor.pose);
    const auto window = window_over({0, -128}, {0, 128});
    CHECK(finds(window, floor));
    CHECK(row.box[0] == 9'599);
    CHECK(meets(window, floor, row));
}

TEST_CASE("the box of a row takes each step in the order of the format text") {
    const khaoz::fp::FpScope scope;
    auto patch = patch_in(0, 0);
    patch.rectangle = {4, 8, 1, 1};
    // Scaled first and turned afterwards, the same corner gives -6400 and the square before.
    const auto turned = search_area(scope, patch, frame_of(1, 1),
                                    effective_transform{-69.57233669541195, 0, 0, 0.7853981633974483, 1.2});
    CHECK(turned.box[0] == -6'399);
    CHECK(turned.first.x == -1);

    // The widening takes this side to one step below zero, and only the step after the margin takes it below -4 m.
    patch.rectangle = {0, 0, 1, 1};
    for (const bool across : {false, true}) {
        CAPTURE(across);
        const auto moved = across ? effective_transform{0x1p-20, 0, 0, 0, 1} : effective_transform{0, 0, 0x1p-20, 0, 1};
        CHECK(search_area(scope, patch, frame_of(1, 1), moved).box[across ? 0 : 1] == -401);
    }
}

TEST_CASE("only a floor with a turn makes a window look further") {
    CHECK_FALSE(is_turned(std::nullopt));
    CHECK_FALSE(is_turned(effective_transform{5, 0, 5, 0, 3}));
    CHECK(is_turned(effective_transform{0, 0, 0, 1e-9, 1}));
    CHECK(turned_reach({-5, 0, 10, 15, 0, 20}) == 10);
    CHECK(turned_reach({0, 0, 0, 4, 0, 64}) == 32);
}

TEST_SUITE_END();
