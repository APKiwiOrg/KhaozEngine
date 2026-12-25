#include "render/foliage_rest_pose.hpp"
#include "render/frustum_planes.hpp"
#include "render_assets_fixture.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <initializer_list>
#include <span>
#include <vector>

namespace {

using namespace khaoz::render;
using namespace khaoz::render::test;

constexpr uint32_t casts = KHAOZ_ASSETS_FOLIAGE_CASTS_SHADOWS;
constexpr uint64_t shrub = first_mesh_key;
constexpr uint64_t fern = first_mesh_key + 1;
constexpr std::array<float, 16> identity{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1};

// The packed rows and the patches of a batch, with plants along the x axis.
struct planting {
    using instance = std::array<float, KHAOZ_ASSETS_FOLIAGE_INSTANCE_BYTES / sizeof(float)>;

    std::vector<instance> instances;
    std::vector<khaoz_assets_foliage_patch> patches;

    planting& patch(uint64_t mesh, uint32_t flags, std::initializer_list<float> places, float motion = 0.5F) {
        khaoz_assets_foliage_patch row{};
        row.mesh_key = mesh;
        row.first_instance = static_cast<uint32_t>(instances.size());
        row.instance_count = static_cast<uint32_t>(places.size());
        row.flags = flags;
        patches.push_back(row);
        for (const float x : places) {
            auto& plant = instances.emplace_back();
            plant.fill(motion);
            std::ranges::copy(identity, plant.begin());
            plant[12] = x;
        }
        return *this;
    }
};

} // namespace

TEST_SUITE("RenderFoliageShadows") {
    TEST_CASE("ACascadeTakesABoxFromAnywhereBeforeItsNearPlane") {
        const frustum_planes cascade{identity, near_plane::skipped};
        CHECK(cascade.intersects_box({-0.2F, -0.2F, 0.2F}, {0.2F, 0.2F, 0.8F}, {}));
        CHECK(cascade.intersects_box({-0.2F, -0.2F, -3}, {0.2F, 0.2F, -2}, {}));
        // Each side of the planes takes the corner that reaches farthest in.
        CHECK(cascade.intersects_box({0.5F, 0, 0.2F}, {3, 1, 0.8F}, {}));
        CHECK(cascade.intersects_box({-3, 0, 0.2F}, {-0.5F, 1, 0.8F}, {}));
        CHECK_FALSE(cascade.intersects_box({3, 0, 0}, {4, 1, 1}, {}));
        CHECK_FALSE(cascade.intersects_box({0, 0, 2}, {1, 1, 3}, {}));
        const frustum_planes camera{identity};
        CHECK_FALSE(camera.intersects_box({-0.2F, -0.2F, -3}, {0.2F, 0.2F, -2}, {}));
        // The planes start at the render origin, and a patch keeps its place in the world.
        const frame_vec3 minimum{4095.8F, -0.2F, 0.2F};
        const frame_vec3 maximum{4096.2F, 0.2F, 0.8F};
        CHECK_FALSE(cascade.intersects_box(minimum, maximum, {}));
        CHECK(cascade.intersects_box(minimum, maximum, {4096, 0, 0}));
    }

    TEST_CASE("TheRestPoseKeepsTheTransformsOfTheCastingPlants") {
        planting plants;
        plants.patch(shrub, casts, {1, 2}).patch(shrub, 0, {3}).patch(fern, casts, {4});
        const foliage_rest_pose rest{plants.patches, std::as_bytes(std::span{plants.instances})};
        REQUIRE(rest.plants().size() == 3);
        CHECK(rest.first(0) == 0);
        CHECK(rest.first(2) == 2);
        for (const auto [plant, instance] : {std::array{0U, 0U}, std::array{1U, 1U}, std::array{2U, 3U}})
            CHECK(std::ranges::equal(rest.plants()[plant], std::span{plants.instances[instance]}.first<16>()));

        planting silent;
        silent.patch(shrub, 0, {1});
        CHECK(foliage_rest_pose(silent.patches, std::as_bytes(std::span{silent.instances})).plants().empty());
    }
}
