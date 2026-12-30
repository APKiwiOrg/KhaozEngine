#include "khaoz/khaoz_producers.h"
#include "tiles_handover_fixture.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <string>
#include <utility>
#include <vector>

namespace {

namespace tiles = khaoz::worlddata::tiles;

constexpr std::uint16_t road = 7;
constexpr std::uint16_t soil = 9;
constexpr std::size_t edge = tiles::region_edge;
constexpr std::size_t block = 10; // the southwest tile of the road, on both axes
constexpr std::size_t side = 3;

constexpr std::size_t tile_at(std::size_t x, std::size_t z) noexcept { return z * edge + x; }

template <class T, class Layer> void fill_square(Layer& layer, std::size_t first, std::size_t size, T value) {
    std::vector<T> values(edge * edge);
    for (std::size_t z = first; z < first + size; ++z)
        for (std::size_t x = first; x < first + size; ++x)
            values[tile_at(x, z)] = value;
    layer.emplace(values);
}

/// Three by three feathered road tiles with one ring of soil around them.
khaoz::test::product_input feathered_road() {
    auto region = khaoz::test::empty_region({0, 0});
    auto& plane = region.planes.front();
    fill_square(plane.underlay, block - 1, side + 2, soil);
    fill_square(plane.overlay, block, side, road);
    fill_square(plane.settings, block, side, tiles::tile_setting::FeatherOverlay);
    std::vector<khaoz::test::region_draft> residents;
    residents.push_back(std::move(region));
    auto input = khaoz::test::catalog_world(std::move(residents));
    input.catalog = khaoz::test::world_catalog();
    auto paved = input.catalog->materials.front();
    paved.key = paved.id = road;
    paved.name = std::string("road");
    input.catalog->materials.push_back(std::move(paved));
    return input;
}

} // namespace

TEST_SUITE_BEGIN("RenderProducersTileGround");

TEST_CASE("a feather follows the outer edge of joined overlay tiles") {
    khaoz::test::handover_document document;
    const auto world = document.prepare_world(feathered_road());
    const std::array<khaoz_producers_material_slot, 3> slots{{{0, 0, 0}, {road, 0, 1}, {soil, 0, 2}}};
    constexpr std::uint32_t capacity = 16384;
    std::vector<khaoz_producers_model_vertex> vertices(capacity), merged(capacity);
    std::vector<float> outlines(std::size_t{capacity} * 3);
    std::vector<std::uint32_t> indices(capacity);
    std::vector<khaoz_producers_ground_range> ranges(edge * edge);

    khaoz_producers_tile_ground_desc desc{};
    desc.byte_size = sizeof(desc);
    desc.abi_version = khaoz_native_abi_version();
    desc.context = world.context;
    desc.feather_width_metres = 0.2F;
    desc.slots = slots.data();
    desc.slot_count = static_cast<std::uint32_t>(slots.size());
    khaoz_producers_tile_ground_buffers buffers{};
    buffers.vertices = vertices.data();
    buffers.merged_vertices = merged.data();
    buffers.outline_normals = outlines.data();
    buffers.indices = indices.data();
    buffers.ranges = ranges.data();
    buffers.vertex_capacity = capacity;
    buffers.range_capacity = static_cast<std::uint32_t>(ranges.size());
    buffers.vertex_stride = sizeof(khaoz_producers_model_vertex);
    buffers.range_stride = sizeof(khaoz_producers_ground_range);
    khaoz_producers_tile_ground_result result{};
    REQUIRE(khaoz_producers_tile_ground(world.lease.token, &desc, &buffers, &result) == KHAOZ_OK);

    // Two triangles, and 16 by 16 pieces of each where a feather of 0.2 m reaches it.
    constexpr std::uint32_t plain = 6, feathered = 2 * 16 * 16 * 3;
    for (std::size_t z = block - 1; z <= block + side; ++z)
        for (std::size_t x = block - 1; x <= block + side; ++x) {
            CAPTURE(x);
            CAPTURE(z);
            const bool paved = x >= block && x < block + side && z >= block && z < block + side;
            const bool centre = x == block + 1 && z == block + 1;
            CHECK(ranges[tile_at(x, z)].count == (paved && !centre ? feathered : plain));
        }
    CHECK(result.vertex_count == 17 * plain + 8 * feathered);
}

TEST_SUITE_END();
