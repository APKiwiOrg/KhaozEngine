#include "render/frustum_planes.hpp"
#include "render/point_shadow_casters.hpp"
#include "render_assets_fixture.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <initializer_list>
#include <limits>
#include <random>
#include <span>
#include <vector>

namespace {

using namespace khaoz::render;
using namespace khaoz::render::test;

constexpr uint32_t casts = KHAOZ_ASSETS_FOLIAGE_CASTS_SHADOWS;
constexpr uint64_t shrub = first_mesh_key;
constexpr uint64_t fern = first_mesh_key + 1;
constexpr float infinite = std::numeric_limits<float>::infinity();
constexpr float not_a_number = std::numeric_limits<float>::quiet_NaN();
constexpr std::array<float, 16> identity{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1};

float next_up(float value) { return std::nextafter(value, infinite); }
float next_down(float value) { return std::nextafter(value, -infinite); }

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

// Two triangle meshes that span one unit around their origin, and the batches a case plants.
class grove {
  public:
    explicit grove(khaoz_gpu_handle device) : scene_(device) {
        register_rigid(scene_.renderer, false, rigid_reflection());
        const auto material_desc = material_request();
        khaoz_render_resource_token material{};
        ok(khaoz_assets_material_create(scene_.renderer, &material_desc, &material, nullptr));
        std::array<std::array<float, 16>, 3> corners{};
        corners[0][0] = corners[0][1] = corners[0][2] = -0.5F;
        corners[1][0] = corners[1][1] = corners[1][2] = 0.5F;
        for (const auto key : {shrub, fern}) {
            auto desc = mesh_request(material);
            desc.vertices = corners.data();
            desc.caller_key = key;
            khaoz_render_resource_token mesh{};
            ok(khaoz_assets_mesh_create(scene_.renderer, &desc, &mesh, nullptr));
        }
    }

    khaoz_render_resource_token plant(const planting& plants) {
        const khaoz_assets_foliage_batch_desc desc{sizeof(desc),
                                                   KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                                                   ++key_,
                                                   plants.instances.data(),
                                                   plants.patches.data(),
                                                   static_cast<uint32_t>(plants.instances.size()),
                                                   static_cast<uint32_t>(std::span{plants.instances}.size_bytes()),
                                                   static_cast<uint32_t>(plants.patches.size()),
                                                   static_cast<uint32_t>(std::span{plants.patches}.size_bytes())};
        khaoz_render_resource_token token{};
        ok(khaoz_assets_foliage_batch_create(scene_.renderer, &desc, &token, nullptr));
        return token;
    }

    [[nodiscard]] casting_patch submit(khaoz_render_resource_token token, uint32_t patch, uint32_t count) const {
        const auto batch = assets().foliage().batch(token);
        khaoz_render_foliage_draw row{};
        row.patch = patch;
        row.instance_count = count;
        return {row, batch, present(assets().plant_mesh(batch.patches[patch].mesh_key))};
    }

    [[nodiscard]] asset_store& assets() const { return resolve(scene_.renderer).assets; }

  private:
    assets_fixture scene_;
    uint64_t key_{};
};

// What the row of one still lamp above the origin holds.
class lamp {
  public:
    lamp() {
        source_.light.shadow_mode = KHAOZ_RENDER_POINT_SHADOW_STATIC;
        source_.light.position_radius[3] = 6.0F;
    }

    uint64_t signature(const grove& scene, std::span<const casting_patch> plants) {
        casters_.collect({}, plants, scene.assets(), {});
        auto request = make_point_shadow_request(source_, {});
        casters_.classify(request);
        CHECK_FALSE(request.touches_moving);
        return request.signature;
    }

    // The plants of a row and the draws they join to.
    std::array<std::size_t, 2> row(const grove& scene, std::span<const casting_patch> plants,
                                   const point_shadow_shape& shape) {
        casters_.collect({}, plants, scene.assets(), {});
        std::vector<point_caster_span> rigid;
        CHECK(casters_.append_spans(shape, point_caster_layer::moving, rigid).empty());
        const auto numbers = casters_.append_spans(shape, point_caster_layer::still, rigid);
        CHECK(rigid.empty());
        const auto seen = numbers.size();
        casters_.foliage().begin_rows();
        return {seen, casters_.foliage().add_row(numbers, 0).count};
    }

  private:
    point_shadow_source source_{};
    point_shadow_casters casters_;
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

    TEST_CASE("TheCasterIndexAnswersWhatAWalkOverEveryCasterAnswers") {
        std::vector<mesh_shadow_bounds> casters;
        for (const float x : {3.0F, 1.0F, 8.0F, -8.0F})
            for (const float place : {x, next_up(x), next_down(x)})
                casters.push_back({{place, 0, 0}, 1});
        for (const float x : {0.0F, not_a_number, infinite, -infinite, 1e9F})
            casters.push_back({{x, 0, 0}, 1});
        for (const float radius : {12.0F, not_a_number, infinite})
            casters.push_back({{13, 0, 0}, radius});
        std::mt19937 random{5741};
        const auto between = [&](int lowest, int highest) {
            const auto range = static_cast<uint32_t>(highest - lowest + 1);
            return static_cast<float>(lowest + static_cast<int>(random() % range));
        };
        // A caster as wide as a cell still stands in one, and a light has to look for it that far out.
        const auto radius_of = [](uint32_t number) { return number % 19 == 0 ? 12.0F : number % 4 == 0 ? 8.0F : 0.5F; };
        for (uint32_t number = 0; number < 480; ++number)
            casters.push_back({{between(-100, 100), between(-10, 10), between(-100, 100)}, radius_of(number)});

        const point_shadow_box unit{{-1, -1, -1}, {1, 1, 1}};
        std::vector<point_shadow_shape> lights{
            {.radius = 2},
            {.radius = 20, .near_radius = 1},
            {.radius = 20, .near_radius = next_up(1)},
            {.radius = 20, .exclusion = unit},
            {.radius = 20, .exclusion = {{-2, -2, -2}, {2, 2, 2}}},
            {.center = {1e9F, 0, 0}, .radius = 2},
            {.radius = infinite},
            {.radius = not_a_number},
            {.center = {not_a_number, 0, 0}, .radius = 2},
        };
        for (uint32_t number = 0; number < 64; ++number)
            lights.push_back({.center = {between(-100, 100), between(-10, 10), between(-100, 100)},
                              .radius = between(1, 40),
                              .near_radius = number % 3 == 0 ? 8.0F : 0.0F});
        point_caster_index index;
        for (const auto& caster : casters)
            index.add(caster);
        index.seal();
        REQUIRE(index.size() == casters.size());
        for (std::size_t light = 0; light < lights.size(); ++light) {
            CAPTURE(light);
            std::vector<uint32_t> expected;
            for (uint32_t number = 0; number < casters.size(); ++number)
                if (touches_point_shell(casters[number], lights[light]))
                    expected.push_back(number);
            CHECK(std::ranges::equal(index.query(lights[light]), expected));
        }

        index.reset();
        for (uint32_t number = 0; number < 4096; ++number)
            index.add({{64.0F * static_cast<float>(number), 0, 0}, 1});
        index.seal();
        CHECK(std::ranges::equal(index.query({.radius = 2}), std::array{0U}));
        CHECK(index.touch_tests() <= 16);
        index.reset();
        index.seal();
        CHECK(index.query({.radius = 2}).empty());
    }
}

TEST_SUITE("RenderPointCasterIndex") {
    TEST_CASE("ALampDrawsEachPlantOnceAndNeighboursOfOneMeshTogether") {
        khaoz::gpu::test::headless device;
        {
            grove scene{device.id};
            planting mixed;
            mixed.patch(shrub, casts, {0, 1, 2})
                .patch(shrub, 0, {9})
                .patch(shrub, casts, {3, 4})
                .patch(fern, casts, {5});
            planting alone;
            alone.patch(fern, casts, {6});
            const auto first = scene.plant(mixed);
            const auto second = scene.plant(alone);
            lamp light;
            const point_shadow_shape wide{.center = {3, 1, 0}, .radius = 20};
            // The shorter submission of a patch adds nothing to the longer one, whichever came first.
            const std::array plants{scene.submit(first, 2, 2),  scene.submit(first, 0, 2), scene.submit(first, 0, 3),
                                    scene.submit(second, 0, 1), scene.submit(first, 3, 1), scene.submit(first, 0, 1)};
            using row = std::array<std::size_t, 2>;
            CHECK(light.row(scene, plants, wide) == row{7, 3});
            CHECK(light.row(scene, std::span{plants}.subspan(1, 1), wide) == row{2, 1});
            CHECK(light.row(scene, std::span{plants}.first(2), wide) == row{4, 2});
            CHECK(light.row(scene, plants, {.center = {2, 0, 0}, .radius = 20, .near_radius = 1}) == row{6, 4});
            CHECK(light.row(scene, plants, {.center = {50, 0, 0}, .radius = 20}) == row{0, 0});
            CHECK(light.row(scene, {}, wide) == row{0, 0});
        }
        device.verify_and_close();
    }

    TEST_CASE("AStillRowKnowsTheMeshesAndTheRestPosesALampReaches") {
        khaoz::gpu::test::headless device;
        {
            grove scene{device.id};
            const auto planted = [&](uint64_t mesh, std::initializer_list<float> places, float motion) {
                return scene.plant(planting{}.patch(mesh, casts, places, motion));
            };
            lamp light;
            const auto known = [&](khaoz_render_resource_token batch, uint32_t count, uint32_t slot = 0) {
                auto patch = scene.submit(batch, 0, count);
                patch.row.uniform_slot = slot;
                patch.row.cull_radius = static_cast<float>(slot);
                return light.signature(scene, std::span{&patch, 1});
            };
            const auto calm = planted(shrub, {1, 2, 50}, 0.25F);
            const auto still = known(calm, 3);
            CHECK(known(calm, 3, 4) == still);
            CHECK(known(planted(shrub, {1, 2, 50}, 0.75F), 3) == still);
            // The third plant stands beyond the light.
            CHECK(known(calm, 2) == still);
            CHECK(known(planted(shrub, {1, 2, 60}, 0.25F), 3) == still);

            CHECK(known(calm, 1) != still);
            CHECK(known(planted(shrub, {1, next_up(2), 50}, 0.25F), 3) != still);
            CHECK(known(planted(fern, {1, 2, 50}, 0.25F), 3) != still);
            CHECK(light.signature(scene, {}) != still);
        }
        device.verify_and_close();
    }
}
