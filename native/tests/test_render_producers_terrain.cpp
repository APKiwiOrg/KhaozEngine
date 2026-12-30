#include "khaoz/khaoz_producers.h"
#include "khaoz/khaoz_terrain.h"
// The producers declare acquire_leased_version by hand. Both headers together make the compiler compare the two.
#include "render/producers/producer_lease.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worldstore_test_document.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>
#include <vector>

namespace {

constexpr float cell = 4.0f;
constexpr float ground = 5.0f;

/// A lease of a field that is flat at one height.
struct flat_field {
    explicit flat_field(float height = ground) {
        const std::array bands{khaoz_terrain_biome_band{
            -std::numeric_limits<float>::infinity(), std::numeric_limits<float>::infinity(), height, 0, 0, {}}};
        khaoz_terrain_config_desc config{};
        config.byte_size = sizeof(config);
        config.abi_version = khaoz_native_abi_version();
        config.bands = bands.data();
        config.band_count = static_cast<uint32_t>(bands.size());
        REQUIRE(khaoz_terrain_set_config(document.token, &config) == KHAOZ_OK);
        khaoz_worldstore_lease_info info{};
        REQUIRE(khaoz_worldstore_lease_current(document.token, &info) == KHAOZ_OK);
        lease.token = info.lease;
    }

    khaoz::test::OwnedWorldDocument document;
    khaoz::test::RetainedLease lease;
};

/// One chunk of resolution 1: four surface vertices, eight skirt vertices and ten triangles.
struct chunk_call {
    khaoz_producers_terrain_chunk_desc desc{};
    std::array<khaoz_producers_model_vertex, 12> vertices{};
    std::array<khaoz_producers_splat_weights, 12> weights{};
    std::array<uint32_t, 30> indices{};
    khaoz_producers_terrain_chunk_buffers buffers{};
    khaoz_producers_terrain_chunk_result result{};

    chunk_call() {
        desc.byte_size = sizeof(desc);
        desc.abi_version = khaoz_native_abi_version();
        desc.cell_x = 2;
        desc.cell_z = -3;
        desc.metres_per_cell = cell;
        desc.resolution = 1;
        desc.skirt_depth = 1;
        desc.snow_line = 60;
        buffers.vertices = vertices.data();
        buffers.weights = weights.data();
        buffers.indices = indices.data();
        buffers.vertex_capacity = static_cast<uint32_t>(vertices.size());
        buffers.index_capacity = static_cast<uint32_t>(indices.size());
        buffers.vertex_stride = sizeof(khaoz_producers_model_vertex);
        buffers.weight_stride = sizeof(khaoz_producers_splat_weights);
    }

    khaoz_status run(khaoz_worldstore_token lease) {
        return khaoz_producers_terrain_chunk(lease, &desc, &buffers, &result);
    }

    bool untouched() const {
        const auto zero = [](std::span<const std::byte> bytes) {
            return std::ranges::all_of(bytes, [](std::byte value) { return value == std::byte{0}; });
        };
        return zero(std::as_bytes(std::span{vertices})) && zero(std::as_bytes(std::span{weights})) &&
               zero(std::as_bytes(std::span{indices}));
    }
};

} // namespace

TEST_SUITE_BEGIN("RenderProducersTerrain");

TEST_CASE("a terrain chunk door meshes the leased version") {
    const flat_field field;
    chunk_call call;

    REQUIRE(call.run(field.lease.token) == KHAOZ_OK);
    CHECK(call.result.vertex_count == 12);
    CHECK(call.result.surface_vertex_count == 4);
    CHECK(call.result.index_count == 30);
    CHECK(call.result.bounds_min[1] == ground - 1);
    CHECK(call.result.bounds_max[1] == ground);
    CHECK(call.result.bounds_max[0] == cell);
    CHECK(call.vertices[3].position[2] == cell);
}

TEST_CASE("the bounds of a terrain chunk keep a height that is not a number") {
    const flat_field field(std::numeric_limits<float>::quiet_NaN());
    chunk_call call;

    REQUIRE(call.run(field.lease.token) == KHAOZ_OK);
    CHECK(std::isnan(call.result.bounds_min[1]));
    CHECK(std::isnan(call.result.bounds_max[1]));
    CHECK(call.result.bounds_min[0] == 0);
    CHECK(call.result.bounds_max[0] == cell);
}

TEST_CASE("a terrain chunk door refuses and writes no mesh") {
    flat_field field;

    SUBCASE("resolution 0") {
        chunk_call call;
        call.desc.resolution = 0;
        CHECK(call.run(field.lease.token) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(call.result.vertex_count == 0);
        CHECK(call.untouched());
    }

    SUBCASE("another ABI number") {
        chunk_call call;
        call.desc.abi_version += 1;
        CHECK(call.run(field.lease.token) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(call.untouched());
    }

    SUBCASE("a stride of another layout") {
        chunk_call call;
        call.buffers.vertex_stride -= 4;
        CHECK(call.run(field.lease.token) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(call.untouched());
    }

    SUBCASE("a short buffer reports the counts it needs") {
        chunk_call call;
        call.buffers.index_capacity -= 1;
        CHECK(call.run(field.lease.token) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(call.result.vertex_count == 12);
        CHECK(call.result.surface_vertex_count == 4);
        CHECK(call.result.index_count == 30);
        CHECK(call.untouched());
    }

    SUBCASE("a short biome buffer") {
        chunk_call call;
        std::array<uint8_t, 4> biomes{9, 9, 9, 9};
        call.buffers.biomes = biomes.data();
        call.buffers.biome_capacity = 3;
        CHECK(call.run(field.lease.token) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(biomes == std::array<uint8_t, 4>{9, 9, 9, 9});
        CHECK(call.untouched());
    }

    SUBCASE("a stale lease") {
        chunk_call call;
        const auto released = field.lease.token;
        REQUIRE(field.lease.release() == KHAOZ_OK);
        CHECK(call.run(released) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(call.result.vertex_count == 0);
        CHECK(call.untouched());
    }
}

TEST_SUITE_END();
