#include "render/water_clipmap.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cmath>
#include <iterator>
#include <limits>
#include <span>

namespace khaoz::render {
namespace {

struct clipmap_case {
    const char* name;
    float cell;
    int32_t ring_cells;
    float geomorph_band;
    uint32_t levels;
    frame_vec3 center;
    std::array<float, 2> half_extents;
    frame_vec3 eye;
    frame_vec3 render_origin;

    [[nodiscard]] water_clipmap_grid grid() const {
        khaoz_render_water_settings settings{};
        settings.clipmap_cell_size = cell;
        settings.clipmap_ring_cells = ring_cells;
        settings.clipmap_geomorph_band = geomorph_band;
        khaoz_render_water_plane plane{};
        std::ranges::copy(center - render_origin, std::begin(plane.center));
        std::ranges::copy(half_extents, std::begin(plane.half_extents));
        plane.clipmap_levels = levels;
        return {water_clipmap_shape{settings}, plane, {eye - render_origin, render_origin}};
    }
};

struct built_grid {
    std::vector<water_clipmap_vertex> vertices;
    std::vector<uint32_t> indices;

    explicit built_grid(const water_clipmap_grid& grid) { grid.append_to(vertices, indices); }
};

uint64_t fold(std::span<const std::byte> bytes) {
    uint64_t hash = UINT64_C(14695981039346656037);
    for (const auto value : bytes)
        hash = (hash ^ std::to_integer<uint8_t>(value)) * UINT64_C(1099511628211);
    return hash;
}

constexpr clipmap_case lake{"three rings",        0.5F, 8, 0.5F, 3, {10.0F, 1.5F, -20.0F}, {400.0F, 300.0F},
                            {3.2F, 12.0F, -4.1F}, {}};

} // namespace

TEST_SUITE("RenderWater") {
    TEST_CASE("AGridHoldsTheBytesTheManagedBuilderWrites") {
        const auto lake_with = [](const char* name, auto change) {
            auto changed = lake;
            changed.name = name;
            change(changed);
            return changed;
        };
        const auto at_eye = [&](const char* name, float line) {
            return lake_with(name, [&](auto& value) { value.eye = {line, 12.0F, -line}; });
        };
        constexpr clipmap_case far{"far render origin",
                                   0.3F,
                                   16,
                                   0.5F,
                                   4,
                                   {180000.3F, 40.0F, -260000.7F},
                                   {400.0F, 300.0F},
                                   {180003.5F, 52.0F, -260004.8F},
                                   {180224.0F, 0.0F, -259968.0F}};
        auto near = far;
        near.name = "near render origin";
        near.render_origin = {180000.0F, 32.0F, -260000.0F};

        struct expected_grid {
            clipmap_case grid;
            std::array<std::size_t, 2> counts;
            std::array<uint64_t, 2> digests;
        };
        // WaterClipmap.Build wrote these bytes from the same inputs.
        const std::array grids{
            expected_grid{lake, {243, 960}, {0x0aade371d034e268U, 0x3b4fdb6a6b16f3a5U}},
            expected_grid{at_eye("just before a snap line", std::nextafter(2.5F, 0.0F)),
                          {243, 960},
                          {0x6b8bc637f242cf28U, 0x3a155a8fc2635905U}},
            expected_grid{at_eye("on a snap line", 2.5F), {243, 960}, {0x3e32e235ad555408U, 0xa931eb029b915e95U}},
            expected_grid{at_eye("just past a snap line", std::nextafter(2.5F, 3.0F)),
                          {243, 960},
                          {0x3e32e235ad555408U, 0xa931eb029b915e95U}},
            expected_grid{lake_with("one ring", [](auto& value) { value.levels = 1; }),
                          {81, 384},
                          {0xf78056f3fe4ff355U, 0x0510bfa9a2e262d5U}},
            expected_grid{lake_with("ten rings",
                                    [](auto& value) {
                                        value.levels = KHAOZ_RENDER_WATER_CLIPMAP_MAX_LEVELS;
                                        value.half_extents = {6000.0F, 5000.0F};
                                    }),
                          {810, 2976},
                          {0x0371d389b3e31e45U, 0x5d5d73b34bade2cbU}},
            expected_grid{lake_with("a ring below the smallest", [](auto& value) { value.ring_cells = 3; }),
                          {243, 960},
                          {0x0aade371d034e268U, 0x3b4fdb6a6b16f3a5U}},
            expected_grid{lake_with("a ring no multiple of four", [](auto& value) { value.ring_cells = 31; }),
                          {2523, 11760},
                          {0xcdffba8f593a16d0U, 0xafbf5299db8b3274U}},
            expected_grid{lake_with("a ring above the largest",
                                    [](auto& value) {
                                        value.cell = 0.25F;
                                        value.ring_cells = 1000;
                                        value.levels = 2;
                                    }),
                          {132098, 688128},
                          {0xd5ec0b91de5637e3U, 0x0cd0df0c09e64a06U}},
            expected_grid{lake_with("a plane smaller than its rings",
                                    [](auto& value) {
                                        value.half_extents = {3.1F, 1.7F};
                                        value.eye = {30.0F, 12.0F, -40.0F};
                                    }),
                          {243, 960},
                          {0xccb24cf171f3f96cU, 0xf87118b008343575U}},
            expected_grid{lake_with("no geomorph band", [](auto& value) { value.geomorph_band = 0.0F; }),
                          {243, 960},
                          {0x401938099260dda8U, 0x3b4fdb6a6b16f3a5U}},
            expected_grid{lake_with("a full geomorph band", [](auto& value) { value.geomorph_band = 1.0F; }),
                          {243, 960},
                          {0x0f400117bc7e4448U, 0x3b4fdb6a6b16f3a5U}},
            expected_grid{lake_with("no cell size",
                                    [](auto& value) {
                                        value.cell = 0.0F;
                                        value.levels = 2;
                                    }),
                          {162, 672},
                          {0x6f937dea71866b89U, 0x26c0bb6a916da0bdU}},
            expected_grid{far, {1156, 4992}, {0xb81c515b21a389b6U, 0xdfd296c5a776bdb8U}},
            expected_grid{near, {1156, 4992}, {0xa98eb140e5b28ac0U, 0xdfd296c5a776bdb8U}},
        };
        for (const auto& [input, counts, digests] : grids) {
            CAPTURE(input.name);
            const auto grid = input.grid();
            const built_grid built{grid};
            CHECK(std::array{built.vertices.size(), built.indices.size()} == counts);
            CHECK(std::array<std::size_t, 2>{grid.slice().vertices, grid.slice().indices} == counts);
            CHECK(std::array{fold(std::as_bytes(std::span{built.vertices})),
                             fold(std::as_bytes(std::span{built.indices}))} == digests);
        }
        CHECK(near.grid().snap_x == far.grid().snap_x);
        CHECK(near.grid().snap_z == far.grid().snap_z);
    }

    TEST_CASE("ARingMeetsTheNextOneOnItsOuterEdge") {
        const built_grid built{lake.grid()};
        struct expected_vertex {
            std::size_t index;
            water_clipmap_vertex vertex;
        };
        const std::array vertices{
            // Level 0: a node of the next ring, two edge vertices between nodes, the centre of a coarse quad halfway
            // through the morph and one vertex inside it.
            expected_vertex{0, {{1.0F, 1.5F, -6.0F}, {0.0F, 0.0F}, 1.0F, 1.0F}},
            expected_vertex{1, {{1.5F, 1.5F, -6.0F}, {0.5F, 0.0F}, 1.0F, 1.0F}},
            expected_vertex{35, {{5.0F, 1.5F, -4.5F}, {0.0F, 0.5F}, 1.0F, 1.0F}},
            expected_vertex{70, {{4.5F, 1.5F, -2.5F}, {0.5F, -0.5F}, 0.75F, 0.5F}},
            expected_vertex{21, {{2.5F, 1.5F, -5.0F}, {0.0F, 0.0F}, 0.5F, 0.0F}},
            // Level 1, then the outermost ring, which has no neighbour to meet.
            expected_vertex{81, {{0.0F, 1.5F, -8.0F}, {0.0F, 0.0F}, 2.0F, 1.0F}},
            expected_vertex{154, {{1.0F, 1.5F, 0.0F}, {1.0F, 0.0F}, 2.0F, 1.0F}},
            expected_vertex{162, {{-4.0F, 1.5F, -12.0F}, {0.0F, 0.0F}, 2.0F, 0.0F}},
            expected_vertex{242, {{12.0F, 1.5F, 4.0F}, {0.0F, 0.0F}, 2.0F, 0.0F}},
        };
        for (const auto& [index, vertex] : vertices) {
            CAPTURE(index);
            CHECK(built.vertices.at(index) == vertex);
        }
    }

    TEST_CASE("ASliceIsBuiltOnlyWhenItHeldAnotherGrid") {
        auto near = lake;
        near.eye[0] = 3.3F;
        auto crossed = lake;
        crossed.eye[0] = 3.6F;
        auto moved = lake;
        moved.render_origin = {16.0F, 0.0F, 0.0F};
        auto small = lake;
        small.levels = 2;
        const auto extent = [](uint32_t planes, const clipmap_case& largest) {
            auto needed = largest.grid().slice();
            needed.planes = planes;
            return needed;
        };

        water_clipmap_slices slices;
        CHECK(slices.fit(extent(2, lake)));
        CHECK(slices.take(0, lake.grid()));
        CHECK(slices.take(1, small.grid()));
        CHECK_FALSE(slices.take(0, near.grid()));
        CHECK(slices.take(0, crossed.grid()));
        CHECK(slices.take(0, moved.grid()));
        CHECK_FALSE(slices.take(1, small.grid()));
        // Another queue order puts each grid in the other plane's slice.
        CHECK(slices.take(0, small.grid()));
        CHECK(slices.take(1, moved.grid()));

        // Fewer planes and smaller grids fit what is there, and what is there keeps its grids.
        CHECK_FALSE(slices.fit(extent(1, small)));
        CHECK_FALSE(slices.take(0, small.grid()));
        CHECK_FALSE(slices.fit(extent(2, lake)));
        CHECK_FALSE(slices.take(1, moved.grid()));
        slices.forget(1);
        CHECK(slices.take(1, moved.grid()));

        // An unset value stays one grid, although a NaN differs from itself.
        auto unset = lake;
        unset.geomorph_band = unset.half_extents[0] = std::numeric_limits<float>::quiet_NaN();
        CHECK(slices.take(0, unset.grid()));
        CHECK_FALSE(slices.take(0, unset.grid()));
        CHECK(slices.take(0, small.grid()));

        // New buffers hold nothing, and a slice keeps the room of the largest grid so far.
        CHECK(slices.fit(extent(3, small)));
        CHECK(slices.extent() == extent(3, lake));
        CHECK(slices.take(0, small.grid()));
        CHECK_FALSE(slices.fit(extent(3, lake)));

        // Room kept from one huge grid gives way when it would push the buffer past a 32-bit size.
        auto largest = lake;
        largest.ring_cells = 256;
        largest.levels = KHAOZ_RENDER_WATER_CLIPMAP_MAX_LEVELS;
        CHECK(slices.fit(extent(1, largest)));
        CHECK(slices.fit(extent(1000, small)));
        CHECK(slices.extent() == extent(1000, small));
    }
}

} // namespace khaoz::render
