#include "khaoz/khaoz_producers.h"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>

namespace {

khaoz_producers_model_vertex corner(std::array<float, 2> at, float red) {
    khaoz_producers_model_vertex vertex{};
    vertex.position[0] = at[0];
    vertex.position[1] = at[1];
    vertex.normal[2] = 1.0F;
    vertex.color[0] = red;
    vertex.uv[0] = 0.25F;
    vertex.tangent[3] = 1.0F;
    return vertex;
}

/// Two placements of one triangle, the second turned by a quarter and twice as large.
struct prop_call {
    std::array<khaoz_producers_model_vertex, 3> source{corner({0, 0}, 0), corner({1, 0}, 0.5F), corner({0, 1}, 1)};
    std::array<std::uint32_t, 3> corners{0, 1, 2};
    std::array<khaoz_producers_prop_mesh, 2> meshes{};
    std::array<khaoz_producers_prop_placement, 2> placements{};
    std::array<khaoz_producers_model_vertex, 6> vertices{};
    std::array<float, 18> outlines{};
    std::array<std::uint32_t, 6> indices{};
    khaoz_producers_prop_cluster_desc desc{};
    khaoz_producers_prop_cluster_buffers buffers{};
    khaoz_producers_prop_cluster_result result{};

    prop_call() {
        meshes[0] = {source.data(), corners.data(), 3, 3};
        placements[0] = {{10.0F, 0.0F, 0.0F}, 1.0F, 0.0F, 0};
        placements[1] = {{0.0F, 4.0F, 0.0F}, 2.0F, 1.57079637F, 0};
        desc.byte_size = sizeof(desc);
        desc.abi_version = khaoz_native_abi_version();
        desc.placements = placements.data();
        desc.meshes = meshes.data();
        desc.placement_count = static_cast<std::uint32_t>(placements.size());
        desc.mesh_count = static_cast<std::uint32_t>(meshes.size());
        desc.placement_stride = sizeof(khaoz_producers_prop_placement);
        desc.mesh_stride = sizeof(khaoz_producers_prop_mesh);
        desc.vertex_stride = sizeof(khaoz_producers_model_vertex);
        buffers.vertices = vertices.data();
        buffers.outline_normals = outlines.data();
        buffers.indices = indices.data();
        buffers.vertex_capacity = static_cast<std::uint32_t>(vertices.size());
        buffers.index_capacity = static_cast<std::uint32_t>(indices.size());
        buffers.vertex_stride = sizeof(khaoz_producers_model_vertex);
    }

    khaoz_status run() { return khaoz_producers_prop_cluster(&desc, &buffers, &result); }

    [[nodiscard]] std::array<std::uint16_t, 6> narrow() const {
        std::array<std::uint16_t, 6> read{};
        std::memcpy(read.data(), indices.data(), sizeof(read));
        return read;
    }

    [[nodiscard]] bool wrote_no_stream() const {
        const auto bytes = std::bit_cast<std::array<std::byte, sizeof(vertices)>>(vertices);
        return bytes == std::array<std::byte, sizeof(vertices)>{} && outlines == std::array<float, 18>{} &&
               indices == std::array<std::uint32_t, 6>{};
    }
};

void check_at(const float* actual, std::array<float, 3> expected) {
    for (std::size_t axis = 0; axis < expected.size(); ++axis) {
        CAPTURE(axis);
        CHECK(actual[axis] == doctest::Approx(expected[axis]));
    }
}

} // namespace

TEST_SUITE_BEGIN("RenderProducersProps");

TEST_CASE("placed props become one mesh in world space") {
    prop_call call;
    // The first triangle names a vertex its source does not have, which falls on the first one.
    call.corners[2] = 3;
    REQUIRE(call.run() == KHAOZ_OK);

    CHECK(call.result.vertex_count == 6);
    CHECK(call.result.index_count == 6);
    CHECK(call.result.index_bytes == 2);
    CHECK(call.result.dropped_corners == 2);
    CHECK((call.result.flags & KHAOZ_PRODUCERS_PROP_CLUSTER_FINITE) != 0);
    CHECK(call.narrow() == std::array<std::uint16_t, 6>{0, 1, 0, 3, 4, 3});
    check_at(call.vertices[1].position, {11, 0, 0});
    // A quarter turn about positive Y sends positive X to negative Z and positive Z to positive X.
    check_at(call.vertices[4].position, {0, 4, -2});
    check_at(call.vertices[5].position, {0, 6, 0});
    check_at(call.vertices[4].normal, {1, 0, 0});
    CHECK(call.vertices[4].color[0] == 0.5F);
    CHECK(call.vertices[4].uv[0] == 0.25F);
    CHECK(call.vertices[4].tangent[3] == 0.0F);
    check_at(call.result.bounds_min, {0, 0, -2});
    check_at(call.result.bounds_max, {11, 6, 0});
    // Both triangles collapsed, so every outline normal is the normal of its own vertex.
    check_at(&call.outlines[12], {1, 0, 0});
}

TEST_CASE("a product is rounded before it is added, so no processor fuses a sum") {
    // The square of this step above one needs more bits than a float has. Fused, its last bit would be left over.
    constexpr float step = 1.0F + std::numeric_limits<float>::epsilon();
    constexpr float rounded = 1.0F + 2.0F * std::numeric_limits<float>::epsilon();
    prop_call call;
    call.source[1] = corner({step, step}, 0);
    call.placements[0] = {{-rounded, -rounded, 0.0F}, step, 0.0F, 0};
    call.desc.placement_count = 1;
    REQUIRE(call.run() == KHAOZ_OK);

    CHECK(call.vertices[1].position[0] == 0.0F);
    CHECK(call.vertices[1].position[1] == 0.0F);
}

TEST_CASE("a cell turns its vertices into their mean and keeps the order of its first one") {
    prop_call call;
    call.placements[1] = {{10.5F, 0.0F, 0.25F}, 1.0F, 0.0F, 0};
    call.desc.cell = 0.75F;
    REQUIRE(call.run() == KHAOZ_OK);

    // The cells along X begin at 9.75 and 10.5, so the first corners of both props are apart and 11 joins 10.5.
    REQUIRE(call.result.vertex_count == 5);
    CHECK(call.result.index_count == 6);
    CHECK(call.narrow() == std::array<std::uint16_t, 6>{0, 1, 2, 1, 3, 4});
    check_at(call.vertices[1].position, {10.75F, 0, 0.125F});
    CHECK(call.vertices[1].color[0] == 0.25F);
    CHECK(call.vertices[1].uv[0] == 0.0F);
    check_at(call.vertices[1].normal, {0, 0, 1});
    check_at(call.vertices[3].position, {11.5F, 0, 0.25F});
}

TEST_CASE("cells at the ends of the number range and positions that are no number end in one pass") {
    prop_call call;
    call.desc.cell = 1e-6F;
    call.placements[0].position[0] = std::numeric_limits<float>::max();
    call.placements[1].position[1] = std::numeric_limits<float>::quiet_NaN();
    call.placements[1].yaw = 0.0F;
    REQUIRE(call.run() == KHAOZ_OK);

    // Every quotient of the first prop is past a 32-bit cell, or zero, so its first two corners share one.
    CHECK(call.result.vertex_count == 4);
    CHECK(call.result.index_count == 0);
    CHECK(call.vertices[0].position[0] == std::numeric_limits<float>::infinity());
}

TEST_CASE("a mesh without a vertex leaves its placement out") {
    prop_call call;
    call.meshes[1] = {nullptr, call.corners.data(), 0, 3};
    call.placements[0].mesh = 1;
    REQUIRE(call.run() == KHAOZ_OK);
    CHECK(call.result.vertex_count == 3);
    CHECK(call.result.index_count == 3);
    check_at(call.vertices[1].position, {0, 4, -2});

    call.placements[1].mesh = 1;
    REQUIRE(call.run() == KHAOZ_OK);
    CHECK(call.result.vertex_count == 0);
    CHECK(call.result.index_count == 0);
    CHECK(call.result.index_bytes == 2);
    check_at(call.result.bounds_max, {0, 0, 0});
}

TEST_CASE("a short buffer reports the counts it needs and writes nothing else") {
    prop_call call;
    SUBCASE("too few vertices") { call.buffers.vertex_capacity = 5; }
    SUBCASE("too few indices") { call.buffers.index_capacity = 5; }
    CHECK(call.run() == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    CHECK(call.result.vertex_count == 6);
    CHECK(call.result.index_count == 6);
    CHECK(call.wrote_no_stream());
}

TEST_CASE("arguments that do not describe the props are refused") {
    prop_call call;
    auto expected = KHAOZ_ERROR_INVALID_ARGUMENT;
    SUBCASE("a mesh outside the table") { call.placements[1].mesh = 2; }
    SUBCASE("vertices without a pointer") { call.meshes[0].vertices = nullptr; }
    SUBCASE("indices without a pointer") { call.meshes[0].indices = nullptr; }
    SUBCASE("placements without a pointer") { call.desc.placements = nullptr; }
    SUBCASE("a stride of another layout") { call.desc.vertex_stride += 4; }
    SUBCASE("a cell below zero") { call.desc.cell = -1.0F; }
    SUBCASE("a cell that is not a number") { call.desc.cell = std::numeric_limits<float>::quiet_NaN(); }
    SUBCASE("a capacity without a buffer") { call.buffers.outline_normals = nullptr; }
    // Both counts wrap in 32 bits. The refusal comes before a vertex is read.
    SUBCASE("vertex counts that wrap") {
        call.meshes[0].vertex_count = 0x80000001U;
        expected = KHAOZ_ERROR_OUT_OF_MEMORY;
    }
    SUBCASE("index counts that wrap") {
        call.meshes[0].index_count = 0x80000001U;
        expected = KHAOZ_ERROR_OUT_OF_MEMORY;
    }
    CHECK(call.run() == expected);
    CHECK(call.result.vertex_count == 0);
    CHECK(call.wrote_no_stream());
}

TEST_SUITE_END();
