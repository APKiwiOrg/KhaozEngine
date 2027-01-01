#include "map_wide_ground.hpp"

#include "worlddata/map/floor_places.hpp"
#include "worlddata/map/folder_row_form.hpp"
#include "worlddata/map/resident_records.hpp"
#include "worlddata/map/surface_incidence.hpp"
#include "worlddata/map/surface_ranges.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <string>
#include <string_view>
#include <tuple>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

struct area_shape {
    std::string_view name;
    std::size_t blocks;
    std::function<bool(std::int32_t x, std::int32_t z)> has;
};

/// The same shapes as in the test of C#, and two that end inside of their slot.
std::vector<area_shape> shapes() {
    return {
        {"full", 1, [](auto, auto) { return true; }},
        {"hole", 24, [](auto x, auto z) { return z < 10 || z > 20 || x < 5 || x > 9; }},
        {"stairs", 64, [](auto x, auto z) { return x <= z; }},
        {"end of a row and start of the next", 2,
         [](auto x, auto z) { return (x == 63 && z == 0) || (x == 0 && z == 1); }},
        {"none", 0, [](auto, auto) { return false; }},
        {"inside", 1, [](auto x, auto z) { return x > 9 && x < 50 && z > 9 && z < 50; }},
        {"two rooms", 2, [](auto x, auto z) { return z > 20 && z < 40 && (x < 8 || x > 57) && (x < 8) == (z < 30); }}};
}

std::vector<std::int32_t> cells_of(const area_shape& shape) {
    std::vector<std::int32_t> cells;
    for (std::int32_t cell = 0; cell < 4096; ++cell)
        if (shape.has(cell % 64, cell / 64))
            cells.push_back(cell);
    return cells;
}

std::vector<cell_block> blocks_of(patch_key_view lattice, const std::vector<std::int32_t>& cells) {
    std::vector<cell_block> blocks;
    each_block(lattice, cells, [&](const cell_block& block) { blocks.push_back(block); });
    return blocks;
}

std::string opening(const std::string& id, const std::string& patch, const std::vector<std::int32_t>& cells) {
    auto text = R"({"type":"opening","id":")" + id + R"(","patch":)" + patch + R"(,"slotCells":[)";
    for (const auto cell : cells)
        text.append(text.back() == '[' ? "" : ",").append(std::to_string(cell));
    return text.append("]}");
}

/// For each patch of two floors whether one of these records on the middle patch of the first floor touches it.
std::vector<bool> touched_by(const std::vector<std::string>& records, const floor_places& places, std::int32_t metres) {
    std::vector<surface_patch> patches;
    for (const std::string_view floor : {"beside", "floor"})
        for (std::int32_t x = -2; x <= 2; ++x)
            for (std::int32_t z = -2; z <= 2; ++z)
                patches.push_back(row_form::read_patch(
                    patch_text(patch_key(floor, x, z), {0, 64},
                               floor == "floor" && x == 0 && z == 0 ? records : std::vector<std::string>{})));
    std::vector<ground_surface> floors(2);
    floors[0].id = "beside";
    floors[1].id = "floor";
    for (auto& floor : floors) {
        floor.frame = imported_metre_centimetre;
        floor.frame.lattice.cell_unit_metres = {metres, 1};
    }
    const resident_records all(patches, floors);
    std::vector<bool> touched;
    for (const auto& list : incident_rows(all, {}, places))
        touched.push_back(!list.empty());
    return touched;
}

} // namespace

TEST_SUITE_BEGIN("map_cell_blocks");

TEST_CASE("cells side by side share a rectangle that covers them and nothing else") {
    for (const auto& shape : shapes()) {
        CAPTURE(shape.name);
        const auto cells = cells_of(shape);
        const auto blocks = blocks_of({"ground", -2, 3}, cells);
        CHECK(blocks.size() == shape.blocks);
        std::vector<int> covered(4096);
        for (const auto& [first, last] : blocks)
            for (std::int32_t cell = first; cell <= last; ++cell)
                if (cell % 64 >= first % 64 && cell % 64 <= last % 64)
                    ++covered.at(static_cast<std::size_t>(cell));
        for (std::int32_t cell = 0; cell < 4096; ++cell)
            REQUIRE(covered.at(static_cast<std::size_t>(cell)) == (shape.has(cell % 64, cell / 64) ? 1 : 0));
    }
}

TEST_CASE("on very far ground each cell keeps its own rectangle") {
    constexpr std::int64_t far = 16'777'216;
    const std::vector<std::int32_t> cells{0, 1, 2, 64, 65, 66};
    for (const auto& [x, z, count] :
         {std::tuple{far - 1, 1 - far, std::size_t{1}}, std::tuple{far, std::int64_t{0}, cells.size()},
          std::tuple{std::int64_t{0}, -far, cells.size()}}) {
        CAPTURE(x);
        CAPTURE(z);
        CHECK(blocks_of({"ground", x, z}, cells).size() == count);
    }
}

TEST_CASE("an area touches the patches that its single cells touch, also on a floor with another transform") {
    const auto key = patch_key("floor", 0, 0);
    // In the metres of the last floor the other one is so large that a whole area has no exact products there.
    struct standing_floor {
        effective_transform pose;
        std::int32_t metres = 1;
    };
    std::size_t other_patches = 0;
    for (const auto& [pose, metres] :
         {standing_floor{{0, 0, 0, 0, 1}}, standing_floor{{30.5, 0, -20.25, 0, 1}},
          standing_floor{{-40, 2, 75, 0.371, 1.2}}, standing_floor{{100, 0, -100, 0.7, 0.01}, 4}})
        for (const auto& shape : shapes()) {
            const auto cells = cells_of(shape);
            if (cells.empty())
                continue;
            CAPTURE(pose.yaw_radians);
            CAPTURE(shape.name);
            const floor_places places(std::vector<floor_places::moved_floor>{{"beside", pose}});
            std::vector<std::string> singles;
            singles.reserve(cells.size());
            for (const auto cell : cells)
                singles.push_back(opening("o" + std::to_string(10'000 + cell), key, {cell}));
            const auto whole = touched_by({opening("area", key, cells)}, places, metres);
            CHECK(whole == touched_by(singles, places, metres));
            other_patches += static_cast<std::size_t>(std::ranges::count(whole, true));
        }
    CHECK(other_patches > 100);
}

TEST_SUITE_END();
