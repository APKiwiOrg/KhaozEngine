#include "common/fp_scope.hpp"
#include "khaoz/khaoz_producers.h"
#include "render/producers/tile_interiors.hpp"
#include "tiles_handover_fixture.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>
#include <string>
#include <utility>
#include <vector>

namespace {

namespace tiles = khaoz::worlddata::tiles;
using namespace khaoz::render::producers;

constexpr interior_window window{-32.0F, -32.0F, 0.25F, 256};

tiles::world_matrix lifted(float height) {
    return {
        {{{1.0F, 0.0F, 0.0F, 0.0F}, {0.0F, 1.0F, 0.0F, 0.0F}, {0.0F, 0.0F, 1.0F, 0.0F}, {0.0F, height, 0.0F, 1.0F}}}};
}

/// A flat quad from x 0 to 10 and z -20 to 0, which is half of the room below.
host_mesh half_roof() {
    static const std::array<std::int32_t, 6> indices{0, 1, 2, 0, 2, 3};
    return {{{0.0F, 0.0F, -20.0F}, {10.0F, 0.0F, -20.0F}, {10.0F, 0.0F, 0.0F}, {0.0F, 0.0F, 0.0F}}, indices};
}

struct heights {
    float floor, ceiling;
};

struct lifted_roof {
    float height;
    std::int64_t id;
};

/// A point of the window in world metres.
struct spot {
    float x, z;
};

/// A room of 20 by 20 metres, so its cells take more than one raster slice, with the given roofs.
struct world {
    std::vector<tiles::interior_volume> volumes;
    std::vector<std::uint32_t> references;
    std::vector<tiles::interior_roof> roofs;
    std::array<std::uint8_t, 4> text{'a', 0, 'b', 0};

    void add_room(const heights& span, std::uint32_t roof_count) {
        tiles::interior_volume volume{};
        volume.tiles = {0, 0, 20, 20};
        volume.sides = {0.0F, 20.0F, -20.0F, 0.0F};
        volume.floor_y_metres = span.floor;
        volume.ceiling_y_metres = span.ceiling;
        volume.roof_count = roof_count;
        volumes.push_back(volume);
    }

    void add_roof(const lifted_roof& added) {
        tiles::interior_roof roof{};
        roof.object_id = added.id;
        roof.archetype_key = {0, 2, true};
        // Each roof has its own archetype id, so each unreadable one has its own row.
        roof.archetype_id = {static_cast<std::uint32_t>(roofs.size() % 2) * 2, 2, true};
        roof.sides = {0.0F, 10.0F, -20.0F, 0.0F};
        roof.local_to_world = lifted(added.height);
        references.push_back(static_cast<std::uint32_t>(roofs.size()));
        roofs.push_back(roof);
    }

    [[nodiscard]] tiles::world_interiors rows() const {
        tiles::world_interiors interiors{};
        interiors.volumes = volumes;
        interiors.roof_references = references;
        interiors.roofs = roofs;
        interiors.text_utf16le = text;
        return interiors;
    }
};

std::uint32_t code_at(std::span<const std::uint8_t> texels, std::size_t at) {
    return (std::uint32_t{texels[at]} << 8U) | std::uint32_t{texels[at + 1]};
}

/// Floor and top code of the cell that holds a point of the window.
std::array<std::uint32_t, 2> codes(std::span<const std::uint8_t> texels, const spot& point) {
    const auto column = static_cast<std::size_t>((point.x - window.min_x) / window.cell_metres);
    const auto row = static_cast<std::size_t>((point.z - window.min_z) / window.cell_metres);
    const auto at = (row * static_cast<std::size_t>(window.cells) + column) * 4;
    return {code_at(texels, at), code_at(texels, at + 2)};
}

/// A region of two planes with a room of four by four tiles of one metre and a roof over it, whose key names "r".
khaoz::test::product_input roofed_room() {
    constexpr std::size_t edge = tiles::region_edge;
    auto region = khaoz::test::empty_region({0, 0}, 2);
    std::vector<std::uint8_t> settings(edge * edge);
    for (std::size_t z = 4; z < 8; ++z)
        for (std::size_t x = 4; x < 8; ++x)
            settings[z * edge + x] = tiles::tile_setting::Indoors;
    region.planes.front().settings.emplace(settings);
    region.objects.push_back(khaoz::test::stored_object(std::string("roof"), {4, 4, 1}));
    std::vector<khaoz::test::region_draft> residents;
    residents.push_back(std::move(region));
    auto input = khaoz::test::catalog_world(std::move(residents));
    input.catalog = khaoz::test::world_catalog();
    tiles::catalog_archetype roof;
    roof.key = std::string("roof");
    roof.id = std::string("roof");
    roof.source_name = std::string("interiors");
    roof.mesh_ref = std::string("r");
    roof.is_roof = true;
    roof.size_x = roof.size_z = 4;
    input.catalog->archetypes.push_back(std::move(roof));
    return input;
}

} // namespace

TEST_SUITE("RenderProducersInteriors") {

    TEST_CASE("a roof lowers the cells that it reaches and a room below its floor is left out") {
        const khaoz::fp::FpScope scope;
        world built;
        built.add_room({0.0F, 3.0F}, 1);
        built.add_roof({2.0F, 7});
        built.add_room({5.0F, 4.0F}, 0);
        const auto rows = built.rows();
        const auto names = name_roof_meshes(rows);
        REQUIRE(names.names.size() == 1);
        const std::array meshes{half_roof()};

        interior_plan plan;
        REQUIRE(plan_interiors(scope, rows, names, meshes, window, false, plan));
        CHECK(plan.encoding.base_y == 0.0F);
        CHECK(plan.encoding.step_y == 0.01F);
        REQUIRE(plan.issues.size() == 1);
        CHECK(plan.issues[0].kind == KHAOZ_PRODUCERS_INTERIOR_ROOM_LEFT_OUT);
        CHECK(plan.issues[0].reason == KHAOZ_PRODUCERS_ROOM_CEILING_BELOW_FLOOR);

        std::vector<std::uint8_t> texels(std::size_t{256} * 256 * 4, 0xff);
        const auto counts =
            raster_interiors(scope, window, plan.encoding, plan.rooms, plan.room_roofs, plan.roofs, texels);
        CHECK(counts.merged_cells == 0);
        CHECK(counts.out_of_range_cells == 0);
        CHECK(codes(texels, {1.1F, -1.1F}) == std::array{0U, 200U});
        CHECK(codes(texels, {19.9F, -19.9F}) == std::array{0U, 300U});
        // The cell that only touches the edge of the roof takes it, the next one does not.
        CHECK(codes(texels, {10.1F, -1.1F}) == std::array{0U, 200U});
        CHECK(codes(texels, {10.3F, -1.1F}) == std::array{0U, 300U});
        CHECK(codes(texels, {20.1F, -1.1F}) == std::array{0U, 0U});
    }

    TEST_CASE("rooms that share cells keep the lowest floor and the highest top, each cell counted once") {
        const khaoz::fp::FpScope scope;
        // The window starts beside the lattice, so its cells keep their own edges at 0.1, 0.35 and so on.
        const interior_window beside{0.1F, 0.1F, 0.25F, 16};
        const interior_room low{0.0F, 2.2F, 0.0F, 2.2F, 0.0F, 3.0F, 0, 0};
        const interior_room high{1.0F, 3.0F, 0.0F, 1.2F, 1.5F, 5.0F, 0, 0};
        const std::array rooms{low, high, low};
        std::vector<std::uint8_t> texels(std::size_t{16} * 16 * 4);
        // The codes start at one metre, above the floor of the low room.
        const auto counts = raster_interiors(scope, beside, {1.0F, 0.01F}, rooms, {}, {}, texels);
        const auto span_of = [&](std::size_t x, std::size_t z) {
            const auto at = (z * 16 + x) * 4;
            return std::array{code_at(texels, at), code_at(texels, at + 2)};
        };
        CHECK(span_of(0, 0) == std::array{0U, 200U});
        CHECK(span_of(4, 0) == std::array{0U, 400U});
        CHECK(span_of(10, 3) == std::array{50U, 400U});
        CHECK(span_of(11, 3) == std::array{0U, 0U});
        CHECK(span_of(7, 7) == std::array{0U, 200U});
        CHECK(counts.merged_cells == 64);
        CHECK(counts.out_of_range_cells == 64);
    }

    TEST_CASE("an unreadable roof keeps the ceiling and names why, and heights without a code are refused") {
        const khaoz::fp::FpScope scope;
        world built;
        built.add_room({0.0F, 3.0F}, 2);
        built.add_roof({std::numeric_limits<float>::infinity(), 7});
        built.add_roof({1.0F, 8});
        built.roofs[1].mesh = {0, 2, true};
        const auto rows = built.rows();
        const auto names = name_roof_meshes(rows);
        REQUIRE(names.names.size() == 2);
        static const std::array<std::int32_t, 3> outside{0, 1, 9};
        std::array meshes{half_roof(), half_roof()};
        meshes[1].indices = outside;

        interior_plan plan;
        REQUIRE(plan_interiors(scope, rows, names, meshes, window, false, plan));
        REQUIRE(plan.issues.size() == 2);
        CHECK(plan.issues[0].reason == KHAOZ_PRODUCERS_ROOF_NOT_FINITE);
        CHECK(plan.issues[1].reason == KHAOZ_PRODUCERS_ROOF_REFUSED);
        CHECK(plan.issues[1].object_id == 8);
        std::vector<std::uint8_t> texels(std::size_t{256} * 256 * 4);
        static_cast<void>(
            raster_interiors(scope, window, plan.encoding, plan.rooms, plan.room_roofs, plan.roofs, texels));
        CHECK(codes(texels, {1.1F, -1.1F}) == std::array{0U, 300U});

        meshes = {host_mesh{}, host_mesh{}};
        interior_plan without;
        REQUIRE(plan_interiors(scope, rows, names, meshes, window, false, without));
        REQUIRE(without.issues.size() == 2);
        CHECK(without.issues[0].reason == KHAOZ_PRODUCERS_ROOF_NOT_GIVEN);

        built.volumes[0].ceiling_y_metres = std::numeric_limits<float>::infinity();
        interior_plan refused;
        CHECK_FALSE(plan_interiors(scope, built.rows(), names, meshes, window, false, refused));
    }

    TEST_CASE("the doors name the meshes of a leased world and write its field") {
        khaoz::test::handover_document document;
        const auto world = document.prepare_world(roofed_room());

        khaoz_producers_interiors_state state{};
        REQUIRE(khaoz_producers_tile_interiors_generation(world.lease.token, &world.context, &state) == KHAOZ_OK);
        CHECK(state.generation != 0);
        CHECK(state.flags == 0);

        std::array<khaoz_producers_text_range, 2> names{};
        std::array<std::uint16_t, 8> units{};
        const khaoz_producers_interior_meshes_buffers name_buffers{names.data(), units.data(), 2, 8};
        khaoz_producers_interior_meshes_result named{};
        REQUIRE(khaoz_producers_tile_interiors_meshes(world.lease.token, &world.context, &name_buffers, &named) ==
                KHAOZ_OK);
        REQUIRE(named.name_count == 1);
        CHECK(units[names[0].offset] == u'r');

        // A flat roof of two metres a side over the south west of the room. Its anchor lies on plane 1, three metres
        // up, so the mesh hangs one metre under it.
        const std::array<float, 12> positions{-2.0F, -1.0F, 0.0F, 0.0F,  -1.0F, 0.0F,
                                              0.0F,  -1.0F, 2.0F, -2.0F, -1.0F, 2.0F};
        const std::array<std::int32_t, 6> indices{0, 1, 2, 0, 2, 3};
        const khaoz_producers_interior_mesh mesh{0, 4, 0, 6};
        khaoz_producers_tile_interiors_desc desc{};
        desc.byte_size = sizeof(desc);
        desc.abi_version = khaoz_native_abi_version();
        desc.context = world.context;
        desc.window_min_z = -16.0F;
        desc.cell_metres = 0.25F;
        desc.cells = 64;
        desc.mesh_count = 1;
        desc.meshes = &mesh;
        desc.positions = positions.data();
        desc.indices = indices.data();
        desc.position_count = 4;
        desc.index_count = 6;
        std::vector<std::uint8_t> texels(std::size_t{64} * 64 * 4);
        std::array<khaoz_producers_interior_issue, 4> issues{};
        std::array<std::uint16_t, 16> text{};
        khaoz_producers_tile_interiors_buffers buffers{};
        buffers.texels = texels.data();
        buffers.issues = issues.data();
        buffers.text = text.data();
        buffers.texel_capacity = static_cast<std::uint32_t>(texels.size() - 1);
        buffers.issue_capacity = 4;
        buffers.text_capacity = 16;
        buffers.issue_stride = sizeof(khaoz_producers_interior_issue);
        khaoz_producers_tile_interiors_result result{};
        CHECK(khaoz_producers_tile_interiors(world.lease.token, &desc, &buffers, &result) ==
              KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(texels == std::vector<std::uint8_t>(texels.size()));

        buffers.texel_capacity = static_cast<std::uint32_t>(texels.size());
        REQUIRE(khaoz_producers_tile_interiors(world.lease.token, &desc, &buffers, &result) == KHAOZ_OK);
        CHECK(result.issue_count == 0);
        const auto top_at = [&](std::size_t x, std::size_t z) { return code_at(texels, (z * 64 + x) * 4 + 2); };
        // Cells count from x 0 and z -16. The roof lies over one corner of the room and the ceiling is higher.
        CHECK(top_at(17, 46) == 200);
        CHECK(top_at(29, 34) == 300);
        CHECK(top_at(2, 2) == 0);

        desc.mesh_count = 0;
        CHECK(khaoz_producers_tile_interiors(world.lease.token, &desc, &buffers, &result) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
    }
}
