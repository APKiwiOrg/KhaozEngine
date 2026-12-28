#include "render/asset_checks.hpp"
#include "render/foliage_anchor.hpp"
#include "render/foliage_pass.hpp"
#include "render/frame_recording.hpp"
#include "render/frustum_planes.hpp"
#include "render/point_shadow_casters.hpp"
#include "render/point_shadow_schedule.hpp"
#include "render_assets_fixture.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <initializer_list>
#include <limits>
#include <map>
#include <optional>
#include <span>
#include <vector>

namespace {

using namespace khaoz::render;
using namespace khaoz::render::test;

constexpr uint64_t shrub = first_mesh_key;
constexpr uint64_t fern = first_mesh_key + 1;
constexpr uint64_t turf = first_mesh_key + 2;
constexpr uint64_t moss = first_mesh_key + 3;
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

    planting& casting(uint64_t mesh, std::initializer_list<float> places, float motion = 0.5F) {
        silent(mesh, places, motion);
        patches.back().flags = KHAOZ_ASSETS_FOLIAGE_CASTS_SHADOWS;
        return *this;
    }

    planting& silent(uint64_t mesh, std::initializer_list<float> places, float motion = 0.5F) {
        khaoz_assets_foliage_patch row{};
        row.mesh_key = mesh;
        row.first_instance = static_cast<uint32_t>(instances.size());
        row.instance_count = static_cast<uint32_t>(places.size());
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

// Triangle meshes that span one unit around their origin, one of them ground, and the batches a case plants.
class grove {
  public:
    explicit grove(khaoz_gpu_handle device) : scene_(device) {
        register_rigid(scene_.renderer, false, rigid_reflection());
        const auto material_desc = material_request();
        ok(khaoz_assets_material_create(scene_.renderer, &material_desc, &material_, nullptr));
        grow(shrub);
        grow(fern);
        grow(turf, KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT);
    }

    void grow(uint64_t key, khaoz_assets_program program = KHAOZ_ASSETS_PROGRAM_MODEL, std::array<float, 3> tip = {}) {
        std::array<std::array<float, 16>, 3> corners{};
        corners[0][0] = corners[0][1] = corners[0][2] = -0.5F;
        corners[1][0] = corners[1][1] = corners[1][2] = 0.5F;
        std::ranges::copy(tip, corners[2].begin());
        auto desc = mesh_request(program == KHAOZ_ASSETS_PROGRAM_MODEL ? material_ : 0);
        desc.vertices = corners.data();
        desc.program = program;
        desc.caller_key = key;
        ok(khaoz_assets_mesh_create(scene_.renderer, &desc, &meshes_[key], nullptr));
    }

    // Another outline in the same bounds takes over the key.
    void reshape(uint64_t key) {
        ok(khaoz_assets_mesh_unpublish(scene_.renderer, meshes_.at(key), nullptr));
        ok(khaoz_assets_release(scene_.renderer, meshes_.at(key), nullptr));
        grow(key, KHAOZ_ASSETS_PROGRAM_MODEL, {0.5F, -0.5F, 0});
    }

    khaoz_render_resource_token plant(const planting& plants, const std::optional<anchor_position>& anchor = {}) {
        khaoz_assets_foliage_batch_desc desc{sizeof(desc),
                                             KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                                             ++key_,
                                             plants.instances.data(),
                                             plants.patches.data(),
                                             static_cast<uint32_t>(plants.instances.size()),
                                             static_cast<uint32_t>(std::span{plants.instances}.size_bytes()),
                                             static_cast<uint32_t>(plants.patches.size()),
                                             static_cast<uint32_t>(std::span{plants.patches}.size_bytes()),
                                             0,
                                             0,
                                             {}};
        if (anchor) {
            desc.flags = KHAOZ_ASSETS_FOLIAGE_ANCHORED;
            std::ranges::copy(*anchor, desc.anchor);
        }
        khaoz_render_resource_token token{};
        ok(khaoz_assets_foliage_batch_create(scene_.renderer, &desc, &token, nullptr));
        keys_[token] = key_;
        return token;
    }

    struct shown {
        uint32_t patch;
        uint32_t count;
    };

    [[nodiscard]] casting_patch submit(khaoz_render_resource_token token, shown plants) const {
        const auto batch = assets().foliage().batch(token);
        khaoz_render_foliage_draw row{};
        row.batch_key = keys_.at(token);
        row.patch = plants.patch;
        row.instance_count = plants.count;
        return {row, batch, present(assets().plant_mesh(batch.patches[plants.patch].mesh_key))};
    }

    [[nodiscard]] renderer_state& renderer() const { return resolve(scene_.renderer); }
    [[nodiscard]] asset_store& assets() const { return renderer().assets; }

  private:
    assets_fixture scene_;
    khaoz_render_resource_token material_{};
    std::map<uint64_t, khaoz_render_resource_token> meshes_;
    std::map<khaoz_render_resource_token, uint64_t> keys_;
    uint64_t key_{};
};

// What the row of one still lamp above the origin holds.
class lamp {
  public:
    lamp() {
        source_.light.shadow_mode = KHAOZ_RENDER_POINT_SHADOW_STATIC;
        source_.light.position_radius[3] = 6.0F;
        history_.slots.install(1);
    }

    uint64_t signature(const grove& scene, std::span<const casting_patch> plants) {
        casters_.collect({}, plants, scene.assets(), {}, {});
        auto request = make_point_shadow_request(source_, {});
        casters_.classify(request);
        CHECK_FALSE(request.touches_moving);
        return request.signature;
    }

    // The plants of a row and the draws they join to.
    std::array<std::size_t, 2> row(const grove& scene, std::span<const casting_patch> plants,
                                   const point_shadow_shape& shape) {
        casters_.collect({}, plants, scene.assets(), {}, {});
        std::vector<point_caster_span> rigid;
        CHECK(casters_.append_spans(shape, point_caster_layer::moving, rigid).empty());
        const auto numbers = casters_.append_spans(shape, point_caster_layer::still, rigid);
        CHECK(rigid.empty());
        const auto seen = numbers.size();
        casters_.foliage().begin_rows();
        return {seen, casters_.foliage().add_row(numbers, 0).count};
    }

    // The rows that one more record draws again.
    std::size_t redrawn(const grove& scene, std::span<const casting_patch> plants) {
        khaoz_render_point_shadow_settings settings{};
        settings.enabled = 1;
        settings.static_budget = 1;
        casters_.collect({}, plants, scene.assets(), {}, {});
        schedule_.prepare(history_, {}, settings, std::span{&source_, 1}, casters_, 0, {});
        schedule_.finish();
        history_ = schedule_.history();
        return schedule_.rows().size();
    }

    // Where the draws of the last row start in the buffer of their batch.
    std::vector<uint32_t> starts(std::size_t draws) {
        std::vector<uint32_t> first;
        first.reserve(draws);
        for (std::size_t draw = 0; draw < draws; ++draw)
            first.push_back(casters_.foliage().call(draw).first_instance);
        return first;
    }

  private:
    point_shadow_source source_{};
    point_shadow_casters casters_;
    point_shadow_schedule schedule_;
    point_shadow_history history_;
};

// Notes whether a view has plants to upload, and can refuse its record behind their upload.
class foliage_probe final : public recording_pass {
  public:
    explicit foliage_probe(const foliage_upload& uploads)
        : recording_pass(recording_slot::after_opaque), uploads_(uploads) {}

    pass_access access(const pass_context&) const override { return {}; }
    void prepare(pass_context& context) override { found = uploads_.access(context).active; }
    void record(record_context& context) override {
        if (refuses)
            context.commands.set_framebuffer({});
    }
    void abandon() noexcept override {}

    bool found{};
    bool refuses{};

  private:
    const foliage_upload& uploads_;
};

// Records views that upload the plants they show or cast, and draws none of them.
class foliage_views {
  public:
    using rows = std::vector<khaoz_render_foliage_draw>;

    foliage_views(khaoz_gpu_handle device, renderer_state& renderer)
        : renderer_(renderer), list_(renderer.gpu.create_commands()) {
        auto passes = pass_list{};
        auto uploads = std::make_unique<foliage_upload>();
        auto probe = std::make_unique<foliage_probe>(*uploads);
        probe_ = probe.get();
        passes.push_back(std::move(uploads));
        passes.push_back(std::move(probe));
        const khaoz_render_renderer_desc desc{sizeof(desc),
                                              KHAOZ_RENDER_DESCRIPTOR_VERSION,
                                              device,
                                              KHAOZ_GPU_BACKEND_VULKAN,
                                              1,
                                              {KHAOZ_GPU_FORMAT_RGBA8_UNORM},
                                              KHAOZ_RENDER_NO_DEPTH,
                                              1,
                                              KHAOZ_RENDER_RENDERER_KEEPS_UPLOADS,
                                              0};
        recording_ =
            std::make_unique<frame_recording>(desc, std::move(passes), std::span{recorded_diagnostics_readers});
    }

    // Whether the view found plants to upload.
    bool record(rows draws, rows casters = {}, float origin = 0) {
        prepared_frame frame;
        frame.newest_asset = newest_asset();
        frame.view.internal_width = frame.view.internal_height = 4;
        frame.view.render_origin[0] = origin;
        frame.images.foliage.slots.resize(1);
        frame.images.foliage.draws = std::move(draws);
        frame.images.foliage.casters = std::move(casters);
        const gfx::recorder commands{renderer_.gpu.borrow(), list_.borrow()};
        commands.begin();
        if (probe_->refuses)
            CHECK_THROWS(static_cast<void>(recording_->record(renderer_, frame, list_.borrow(), {})));
        else
            static_cast<void>(recording_->record(renderer_, frame, list_.borrow(), {}));
        commands.end();
        renderer_.gpu.submit(list_.borrow());
        REQUIRE(renderer_.gpu.drain());
        return probe_->found;
    }

    void refuse(rows draws) {
        probe_->refuses = true;
        record(std::move(draws));
        probe_->refuses = false;
    }

    // The anchors that the last view with a whole record wrote.
    [[nodiscard]] std::vector<std::byte> anchors() const {
        uint32_t size{};
        khaoz_render_refusal refusal{};
        std::vector<std::byte> bytes(sizeof(foliage_anchor_block) * 4);
        REQUIRE(recording_->copy_diagnostics({.destination = bytes.data(),
                                              .capacity = static_cast<uint32_t>(bytes.size()),
                                              .kind = KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_ANCHORS,
                                              .size = size},
                                             refusal) == KHAOZ_OK);
        bytes.resize(size);
        return bytes;
    }

  private:
    renderer_state& renderer_;
    gfx::owned_handle<gfx::object_kind::commands> list_;
    foliage_probe* probe_{};
    std::unique_ptr<frame_recording> recording_;
};

std::vector<std::byte> blocks(std::initializer_list<anchor_position> anchors, float origin = 0) {
    std::vector<std::byte> bytes;
    for (const auto& anchor : anchors) {
        const auto block = anchor_block(anchor, {origin, 0, 0});
        const auto row = std::as_bytes(std::span{&block, 1});
        bytes.insert(bytes.end(), row.begin(), row.end());
    }
    return bytes;
}

} // namespace

TEST_SUITE("RenderFoliageShadows") {
    TEST_CASE("ACascadeTakesABoxFromAnywhereBeforeItsNearPlane") {
        const frustum_planes cascade{identity, near_plane::skipped};
        CHECK(cascade.intersects_box({-0.2F, -0.2F, 0.2F}, {0.2F, 0.2F, 0.8F}));
        CHECK(cascade.intersects_box({-0.2F, -0.2F, -3}, {0.2F, 0.2F, -2}));
        // Each side of the planes takes the corner that reaches farthest in.
        CHECK(cascade.intersects_box({0.5F, 0, 0.2F}, {3, 1, 0.8F}));
        CHECK(cascade.intersects_box({-3, 0, 0.2F}, {-0.5F, 1, 0.8F}));
        CHECK_FALSE(cascade.intersects_box({3, 0, 0}, {4, 1, 1}));
        CHECK_FALSE(cascade.intersects_box({0, 0, 2}, {1, 1, 3}));
        const frustum_planes camera{identity};
        CHECK_FALSE(camera.intersects_box({-0.2F, -0.2F, -3}, {0.2F, 0.2F, -2}));
    }

    TEST_CASE("TheRestPoseKeepsTheTransformsOfTheCastingPlants") {
        planting plants;
        plants.casting(shrub, {1, 2}).silent(shrub, {3}).casting(fern, {4});
        const auto instances = std::as_bytes(std::span{plants.instances});
        // The shorter pieces end inside a transform and inside what follows it.
        for (const std::size_t piece : {std::size_t{20}, instances.size()}) {
            foliage_rest_pose rest{plants.patches};
            for (std::size_t offset = 0; offset < instances.size(); offset += piece)
                rest.add(plants.patches, offset, instances.subspan(offset, std::min(piece, instances.size() - offset)));
            REQUIRE(rest.plants().size() == 3);
            CHECK(rest.first(0) == 0);
            CHECK(rest.first(2) == 2);
            for (const auto [plant, instance] : {std::array{0U, 0U}, std::array{1U, 1U}, std::array{2U, 3U}})
                CHECK(std::ranges::equal(rest.plants()[plant], std::span{plants.instances[instance]}.first<16>()));
        }

        planting grass;
        grass.silent(shrub, {1});
        foliage_rest_pose bare{grass.patches};
        bare.add(grass.patches, 0, std::as_bytes(std::span{grass.instances}));
        CHECK(bare.plants().empty());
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
        uint32_t scattered = 5741;
        const auto between = [&](int lowest, int highest) {
            const auto range = static_cast<uint32_t>(highest - lowest + 1);
            scattered = scattered * 1664525U + 1013904223U;
            return static_cast<float>(lowest + static_cast<int>((scattered >> 16U) % range));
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
            mixed.casting(shrub, {0, 1, 2}).silent(shrub, {9}).casting(shrub, {3, 4}).casting(fern, {5});
            planting alone;
            alone.casting(fern, {6});
            const auto first = scene.plant(mixed);
            const auto second = scene.plant(alone);
            lamp light;
            const point_shadow_shape wide{.center = {3, 1, 0}, .radius = 20};
            // The shorter submission of a patch adds nothing to the longer one, whichever came first.
            const std::array plants{scene.submit(first, {2, 2}), scene.submit(first, {0, 2}),
                                    scene.submit(first, {0, 3}), scene.submit(second, {0, 1}),
                                    scene.submit(first, {3, 1}), scene.submit(first, {0, 1})};
            using row = std::array<std::size_t, 2>;
            CHECK(light.row(scene, plants, wide) == row{7, 3});
            CHECK(light.row(scene, std::span{plants}.subspan(1, 1), wide) == row{2, 1});
            CHECK(light.row(scene, std::span{plants}.first(2), wide) == row{4, 2});
            CHECK(light.row(scene, plants, {.center = {2, 0, 0}, .radius = 20, .near_radius = 1}) == row{6, 4});
            CHECK(light.row(scene, plants, {.center = {50, 0, 0}, .radius = 20}) == row{0, 0});
            CHECK(light.row(scene, {}, wide) == row{0, 0});

            // A lamp draws anchored plants from their batch, where the silent one stands between the shrubs.
            const auto anchored = scene.plant(mixed, anchor_position{3, 0, 0});
            const std::array apart{scene.submit(anchored, {3, 1}), scene.submit(anchored, {2, 2}),
                                   scene.submit(anchored, {0, 3})};
            REQUIRE(light.row(scene, apart, wide) == row{6, 3});
            CHECK(light.starts(3) == std::vector<uint32_t>{0, 4, 6});
            CHECK(light.row(scene, apart, {.center = {-1, 0, 0}, .radius = 5.5F}) == row{3, 1});
        }
        device.verify_and_close();
    }

    TEST_CASE("APatchWithoutAPlantMeshTakesNoRoomAndDrawsNothing") {
        khaoz::gpu::test::headless device;
        {
            grove scene{device.id};
            planting mixed;
            mixed.casting(shrub, {0, 1}).casting(turf, {2}).casting(moss, {3}).casting(shrub, {4});
            const auto batch = scene.plant(mixed);
            const auto anchored = scene.plant(mixed, anchor_position{});
            lamp light;
            const point_shadow_shape wide{.center = {2, 1, 0}, .radius = 20};
            using row = std::array<std::size_t, 2>;
            using places = std::vector<uint32_t>;
            const std::array shrubs{scene.submit(batch, {0, 2}), scene.submit(batch, {3, 1})};
            REQUIRE(light.row(scene, shrubs, wide) == row{3, 1});
            CHECK(light.starts(1) == places{0});
            // The moss gets its mesh after its batch, and then stands between the shrubs.
            scene.grow(moss);
            const std::array plants{shrubs[0], scene.submit(batch, {2, 1}), shrubs[1]};
            REQUIRE(light.row(scene, plants, wide) == row{4, 3});
            CHECK(light.starts(3) == places{0, 2, 3});
            // The place of an anchored plant is its own in the batch, whichever meshes are there.
            const std::array apart{scene.submit(anchored, {0, 2}), scene.submit(anchored, {2, 1}),
                                   scene.submit(anchored, {3, 1})};
            REQUIRE(light.row(scene, apart, wide) == row{4, 3});
            CHECK(light.starts(3) == places{0, 3, 4});

            foliage_views views{device.id, scene.renderer()};
            auto ground = shrubs[0].row;
            ground.patch = 1;
            CHECK(views.record({shrubs[0].row}));
            CHECK_FALSE(views.record({ground}));
        }
        device.verify_and_close();
    }

    TEST_CASE("AStillRowKnowsTheMeshesAndTheRestPosesALampReaches") {
        khaoz::gpu::test::headless device;
        {
            grove scene{device.id};
            const auto planted = [&](uint64_t mesh, std::initializer_list<float> places, float motion) {
                return scene.plant(planting{}.casting(mesh, places, motion));
            };
            lamp light;
            const auto known = [&](khaoz_render_resource_token batch, uint32_t count) {
                const auto patch = scene.submit(batch, {0, count});
                return light.signature(scene, std::span{&patch, 1});
            };
            const auto calm = planted(shrub, {1, 2, 50}, 0.25F);
            const auto still = known(calm, 3);
            auto elsewhere = scene.submit(calm, {0, 3});
            elsewhere.row.uniform_slot = 4;
            elsewhere.row.cull_radius = 4;
            CHECK(light.signature(scene, std::span{&elsewhere, 1}) == still);
            CHECK(known(planted(shrub, {1, 2, 50}, 0.75F), 3) == still);
            // The third plant stands beyond the light.
            CHECK(known(calm, 2) == still);
            CHECK(known(planted(shrub, {1, 2, 60}, 0.25F), 3) == still);

            CHECK(known(calm, 1) != still);
            CHECK(known(planted(shrub, {1, next_up(2), 50}, 0.25F), 3) != still);
            CHECK(known(planted(fern, {1, 2, 50}, 0.25F), 3) != still);
            CHECK(light.signature(scene, {}) != still);

            const auto redrawn = [&] {
                const auto patch = scene.submit(calm, {0, 3});
                return light.redrawn(scene, std::span{&patch, 1});
            };
            REQUIRE(redrawn() == 1);
            CHECK(redrawn() == 0);
            scene.reshape(shrub);
            CHECK(redrawn() == 1);
            CHECK(redrawn() == 0);

            // The same places in the world from two anchors.
            const auto anchored = [&](int64_t at, std::initializer_list<float> places) {
                return known(scene.plant(planting{}.casting(shrub, places), anchor_position{at, 0, 0}),
                             static_cast<uint32_t>(places.size()));
            };
            const auto near_by = anchored(1, {1, 2});
            CHECK(anchored(1, {1, 2}) == near_by);
            CHECK(anchored(1, {1, 2, 49}) == near_by);
            CHECK(anchored(2, {0, 1}) != near_by);
            CHECK(anchored(2, {1, 2}) != near_by);
            CHECK(anchored(1, {1, next_up(2)}) != near_by);
            CHECK(anchored(50, {1, 2}) == light.signature(scene, {}));
        }
        device.verify_and_close();
    }

    TEST_CASE("AnAnchorIsWrittenOnceInEveryRecord") {
        khaoz::gpu::test::headless device;
        {
            grove scene{device.id};
            const auto plants = planting{}.casting(shrub, {0, 1});
            const anchor_position here{3, 0, -2};
            const anchor_position distant{65539, 1, -32770};
            const auto row = [&](khaoz_render_resource_token batch) { return scene.submit(batch, {0, 2}).row; };
            const auto near_row = row(scene.plant(plants, here));
            const auto plain_row = row(scene.plant(plants));
            const auto distant_row = row(scene.plant(plants, distant));
            foliage_views views{device.id, scene.renderer()};

            CHECK(views.record({distant_row, plain_row}, {near_row, plain_row, distant_row}));
            CHECK(views.anchors() == blocks({distant, here}));
            // A later view of the same frame.
            CHECK(views.record({near_row, plain_row}, {near_row}, 64));
            CHECK(views.anchors() == blocks({here}, 64));
            views.refuse({near_row, distant_row});
            CHECK(views.record({distant_row}));
            CHECK(views.anchors() == blocks({distant}));
            CHECK(views.record({plain_row}, {plain_row}));
            CHECK(views.anchors().empty());
        }
        device.verify_and_close();
    }
}
