#include "worlddata/tiles/clearance_solid.hpp"

#include "common/fp_scope.hpp"
#include "tiles_clearance_fixture.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"

#include <array>
#include <cmath>
#include <cstdint>
#include <limits>
#include <optional>
#include <ostream>
#include <string_view>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

void add_solid(manifest_frame& rows, const solid_result& result) {
    const auto& [solid, fault, requested_cells] = result;
    REQUIRE(fault != solid_fault::too_many_samples);
    REQUIRE(solid.has_value() == (fault == solid_fault::none));
    rows.present_row(7, solid.has_value());
    rows.text(8, fault == solid_fault::cell_size ? std::optional<std::string_view>("cellSize") : std::nullopt);
    rows.number(9, field_type::i64,
                fault == solid_fault::too_many_cells ? std::optional(requested_cells) : std::nullopt);
}

} // namespace

void replay_solid(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    REQUIRE(input.word() == 3);
    REQUIRE(inventory_member(step.entry, "operation").string() == "prepare-geometry");

    manifest_frame rows;
    for (auto meshes = input.word(); meshes != 0; --meshes) {
        const auto mesh = read_mesh(input);
        const auto cell_size = single(input);
        const auto products = static_cast<std::uint8_t>(input.word());
        const auto result = prepare_clearance_geometry(step.scope, mesh.view(), cell_size, products);
        REQUIRE(result.mesh.fault == mesh_fault::none);
        if (result.samples)
            add_samples(rows, *result.samples);
        if (result.solid)
            add_solid(rows, *result.solid);
        for (auto points = input.word(); points != 0; --points) {
            const auto point = read_vector(input);
            if (!result.solid || !result.solid->solid)
                continue;
            const auto depth = depth_at(step.scope, *result.solid->solid, point);
            rows.number(10, field_type::f32,
                        std::optional(std::isnan(depth) ? std::numeric_limits<float>::quiet_NaN() : depth));
        }
    }
    input.end();
    sink.append(step, rows.encode(step.input.step));
}

} // namespace khaoz::worlddata::tiles::trace

namespace {

using namespace khaoz::worlddata::tiles;
using namespace khaoz::test;
using khaoz::fp::FpScope;

constexpr std::uint8_t both_products = samples_product | solid_product;

/// Two triangles of one point each, at the origin and at the far corner.
mesh_input apart(float x, float z) { return {{{0.0F, 0.0F, 0.0F}, {x, 0.0F, z}}, {0, 0, 0, 1, 1, 1}}; }

/// A closed cube from minus one to one on every axis.
mesh_input cube() {
    mesh_input mesh;
    for (const float y : {-1.0F, 1.0F})
        for (const float z : {-1.0F, 1.0F})
            for (const float x : {-1.0F, 1.0F})
                mesh.positions.push_back({x, y, z});
    mesh.indices = {0, 1, 3, 0, 3, 2, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4,
                    2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 3, 7, 1, 7, 5};
    return mesh;
}

TEST_SUITE("tiles_solid") {
    TEST_CASE("OversizedSolidLeavesSamplesUsable") {
        const FpScope scope;
        // The centre lies in the third of four cells, so it is two cells less half a cell from the side.
        const auto closed = taken(prepare_clearance_geometry(scope, cube().view(), 0.5F, both_products).solid);
        CHECK(closed.fault == solid_fault::none);
        CHECK(closed.requested_cells == 16);
        const auto solid = taken(closed.solid);
        CHECK(depth_at(scope, solid, {0.0F, 0.0F, 0.0F}) == 0.75F);
        CHECK(depth_at(scope, solid, {0.0F, 0.875F, 0.0F}) == 0.125F);
        CHECK(depth_at(scope, solid, {0.0F, 0.0F, 1.5F}) == 0.0F);

        const auto sparse = apart(4194304.5F, 0.0F);
        const auto oversized = prepare_clearance_geometry(scope, sparse.view(), 1.0F, both_products);
        const auto refused = taken(oversized.solid);
        CHECK(refused.fault == solid_fault::too_many_cells);
        CHECK(refused.requested_cells == max_solid_cells + 1);
        CHECK_FALSE(refused.solid.has_value());
        const auto samples = taken(oversized.samples);
        CHECK(samples.fault == sample_fault::none);
        CHECK((bits(taken(samples.samples).points) == bits(sparse.positions)));
    }

    TEST_CASE("OnlyKnownBitsOfAnAcceptedMeshGiveProducts") {
        const FpScope scope;
        const auto unknown = prepare_clearance_geometry(scope, cube().view(), 0.5F, 0xfc);
        CHECK(unknown.mesh.fault == mesh_fault::none);
        CHECK(unknown.mesh.mesh.has_value());
        CHECK_FALSE(unknown.samples.has_value());
        CHECK_FALSE(unknown.solid.has_value());

        auto broken = cube();
        broken.indices.back() = 8;
        const auto refused = prepare_clearance_geometry(scope, broken.view(), 0.5F, both_products);
        CHECK(refused.mesh.fault == mesh_fault::index_out_of_range);
        CHECK(refused.mesh.element == 35);
        CHECK_FALSE(refused.samples.has_value());
        CHECK_FALSE(refused.solid.has_value());
    }

    TEST_CASE("GridMayFillTheBudgetExactly") {
        const FpScope scope;
        const auto laid_out = [&](float x, float z) { return lay_out_solid(scope, accept(scope, apart(x, z)), 1.0F); };
        const auto row = laid_out(4194304.0F, 0.0F), square = laid_out(2048.0F, 2048.0F);
        CHECK(row.fault == solid_fault::none);
        CHECK(row.requested_cells == max_solid_cells);
        CHECK((row.cells_x == 4194304 && row.cells_z == 1));
        CHECK(square.fault == solid_fault::none);
        CHECK((square.cells_x == 2048 && square.cells_z == 2048));

        const auto next = laid_out(0.0F, 4194304.5F);
        CHECK(next.fault == solid_fault::too_many_cells);
        CHECK(next.requested_cells == max_solid_cells + 1);
        CHECK((next.cells_x == 0 && next.cells_z == 0));
    }

    TEST_CASE("TallMeshIsRefusedByItsSamplesAtHalfTheCellSize") {
        const FpScope scope;
        // Folded edges of 1073741760 and 34 half steps and a single point reach the limit over one cell.
        mesh_input tall{{{0.0F, 0.0F, 0.0F}, {0.0F, 536870880.0F, 0.0F}, {0.0F, 17.0F, 0.0F}},
                        {0, 1, 0, 0, 2, 0, 0, 0, 0}};
        CHECK(lay_out_solid(scope, accept(scope, tall), 1.0F).fault == solid_fault::none);
        tall.indices.insert(tall.indices.end(), {0, 0, 0});
        const auto mesh = accept(scope, tall);
        // Fatal, because a limit that lets this through would visit two billion samples.
        REQUIRE(lay_out_solid(scope, mesh, 1.0F).fault == solid_fault::too_many_samples);
        const auto refused = build_solid(scope, mesh, 1.0F);
        CHECK(refused.fault == solid_fault::too_many_samples);
        CHECK(refused.requested_cells == 1);
        CHECK_FALSE(refused.solid.has_value());
        CHECK(count_samples(scope, mesh, 1.0F).has_value());

        // The height overflows, so both products are refused, each with its own reason.
        const mesh_input endless{{{0.0F, 0.0F, 0.0F}, {0.0F, 0x1p64F, 0.0F}}, {0, 1, 0}};
        const auto result = prepare_clearance_geometry(scope, endless.view(), 1.0F, both_products);
        CHECK(taken(result.samples).fault == sample_fault::too_many_points);
        CHECK(taken(result.solid).fault == solid_fault::too_many_samples);

        const mesh_input wide{{{0.0F, 0.0F, 0.0F}, {0x1p64F, 0.0F, 0.0F}}, {0, 1, 0}};
        CHECK(lay_out_solid(scope, accept(scope, wide), 1.0F).fault == solid_fault::too_many_cells);
    }
}

} // namespace
