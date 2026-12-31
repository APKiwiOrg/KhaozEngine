#include "common/fp_scope.hpp"
#include "tiles_product_fixture.hpp"
#include "worlddata/tiles/pick_cut.hpp"
#include "worlddata/tiles/pick_surface.hpp"

#include <array>
#include <cmath>
#include <cstdint>
#include <limits>
#include <ostream>
#include <utility>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
} // namespace

TEST_SUITE("tiles_pick") {
    TEST_CASE("PreparedWaterClampsItsEdgeUntilDrawnGroundTiesIt") {
        auto input = test::empty_world();
        auto body = test::empty_region({0, 0});
        body.planes.front().underlay.emplace(4096);
        test::set_tile(body.planes.front().underlay, 3 * 64 + 4, 9);
        input.residents.push_back(std::move(body));
        test::product_document document;
        const auto world = document.publish(input);
        const khaoz::fp::FpScope scope;
        product_outcome failure;
        const auto view = product_view_of(*world.snapshot, product_need::world);
        const ray_request ray{0, {4.F, 3.F, -3.5F}, {0.F, -1.F, 0.F}, 10.F};
        std::array water{khaoz_tiles_pick_water{3.5F, -3.5F, .25F, .5F, .5F}};
        std::array regions{khaoz_tiles_pick_region{{0, 0}, 0, 1, 1}};
        const scene_pick_inputs scene{regions, water, nullptr, {}, {}};

        const auto near = pick_surface(scope, view, -1, ray, scene, failure);
        REQUIRE(near.found);
        CHECK(near.tile.x == 3);
        CHECK(near.tile.z == 3);
        CHECK(near.distance_metres == 2.75F);

        water.front().surface_y = 0.F;
        const auto tied = pick_surface(scope, view, -1, ray, scene, failure);
        REQUIRE(tied.found);
        CHECK(tied.tile.x == 4);
        CHECK(tied.tile.z == 3);
        CHECK(tied.distance_metres == 3.F);

        regions.front().has_ground_mesh = 0;
        const auto without_mesh = pick_surface(scope, view, -1, ray, scene, failure);
        REQUIRE(without_mesh.found);
        CHECK(without_mesh.tile.x == 3);
        CHECK(without_mesh.distance_metres == 3.F);
        CHECK_FALSE(failure.failed());
    }

    TEST_CASE("CutLeavesAtTheFirstRepresentedPositionOutsideItsHeightSpan") {
        const khaoz::fp::FpScope scope;
        const std::array<std::uint8_t, 4> texels{0, 5, 0, 8};
        const khaoz_tiles_pick_cut cut{texels.data(), 4, 1, 8192., 8192., -8192., 0.F, 0.F, 1.F, 0.F, 1.F};
        const vec3 start{8192.5F, 8197.F, -8191.5F}, direction{0.F, 1.F, 0.F};
        REQUIRE(pick_cut_contains(cut, start));

        const auto visible = pick_first_uncut(cut, start, direction, {0.F, 6.F});
        const float edge = visible.value_or(std::numeric_limits<float>::infinity());
        REQUIRE(std::isfinite(edge));
        const float previous = std::nextafter(edge, -std::numeric_limits<float>::infinity());
        CHECK(pick_cut_contains(cut, {start.x, start.y + previous, start.z}));
        CHECK_FALSE(pick_cut_contains(cut, {start.x, start.y + edge, start.z}));
    }
}
