#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "render/foliage_anchor.hpp"
#include "render/point_shadow_schedule.hpp"
#include "render_assets_fixture.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <span>
#include <string_view>
#include <tuple>
#include <vector>

namespace khaoz::render {
namespace {

void create_cube(const test::assets_fixture& fixture) {
    test::register_rigid(fixture.renderer, false, test::rigid_reflection());
    const auto material_desc = test::material_request();
    khaoz_render_resource_token material{};
    test::ok(khaoz_assets_material_create(fixture.renderer, &material_desc, &material, nullptr));
    std::array<std::array<float, 16>, 3> vertices{};
    vertices[0][0] = vertices[0][1] = vertices[0][2] = -0.5F;
    vertices[1][0] = vertices[1][1] = vertices[1][2] = 0.5F;
    auto mesh_desc = test::mesh_request(material);
    mesh_desc.vertices = vertices.data();
    khaoz_render_resource_token mesh{};
    test::ok(khaoz_assets_mesh_create(fixture.renderer, &mesh_desc, &mesh, nullptr));
}

khaoz_render_rigid_instance cube_at(frame_vec3 position) noexcept {
    constexpr std::array<float, 16> identity{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1};
    khaoz_render_rigid_instance rigid{};
    rigid.mesh_key = test::first_mesh_key;
    rigid.flags = KHAOZ_RENDER_RIGID_CASTS_SHADOWS;
    std::ranges::copy(identity, rigid.transform);
    std::ranges::copy(position, rigid.transform + 12);
    return rigid;
}

struct lamp_scene {
    gfx::device device{{}};
    resource_registry resources{device};
    program_table programs{device, resources, gfx::payload_kind::spirv};
    rigid_resources shared{device, resources};
    asset_store assets{device, programs, shared};
    packed_rigid_instances rigid;
    std::array<recording_mesh, 2> meshes;
    std::array<point_shadow_source, 2> lights{};
    point_caster_rules rules{};
    khaoz_render_frame_view view{};
    khaoz_assets_foliage_patch patch{};
    foliage_rest_pose rest;
    foliage_anchor anchor;
    casting_patch plant{};
    uint32_t plant_count{1};

    lamp_scene() {
        for (auto& mesh : meshes) {
            mesh.vertices = gfx::buffer_handle{1};
            mesh.shadow_bounds = {{}, 0.5F};
        }
        rigid.runs = {{.mesh_key = 10, .count = 3}, {.mesh_key = 20, .start = 3, .count = 1}};
        rigid.shadow_sources = {caster(0), caster(1), caster(3), caster(2)};
        for (uint32_t i = 0; i < lights.size(); ++i) {
            lights[i].index = i;
            lights[i].light.shadow_key = i + 1;
            lights[i].light.shadow_mode = KHAOZ_RENDER_POINT_SHADOW_STATIC;
            lights[i].light.position_radius[0] = static_cast<float>(i) * 64.0F;
            lights[i].light.position_radius[3] = 6.0F;
        }

        patch.flags = KHAOZ_ASSETS_FOLIAGE_CASTS_SHADOWS;
        patch.instance_count = 1;
        plant.row.instance_count = 1;
        plant.batch = {.token = 1, .instances = {}, .patches = std::span{&patch, 1}, .rest = &rest, .anchor = &anchor};
        plant.mesh.token = 20;
        plant.mesh.shadow_bounds = {{}, 0.5F};
        set_plant(3);
    }

    static rigid_shadow_source caster(float x) {
        rigid_shadow_source result{};
        const auto row = cube_at({x, 0, 0});
        std::ranges::copy(row.transform, result.transform.begin());
        result.kind = shadow_cast_kind::opaque;
        return result;
    }

    void set_plant(float x) {
        rest = foliage_rest_pose{std::span{&patch, 1}};
        const auto matrix = caster(x).transform;
        rest.add(std::span{&patch, 1}, 0, std::as_bytes(std::span{matrix}));
        ++plant.batch.token;
    }

    void collect(point_shadow_casters& casters) const {
        casters.collect(rigid, std::span{&plant, plant_count}, assets, recording_meshes{meshes}, rules);
    }
};

void compare_draw_spans(point_shadow_casters& reused, point_shadow_casters& fresh, const point_shadow_shape& shape,
                        point_caster_layer layer) {
    std::vector<point_caster_span> actual;
    std::vector<point_caster_span> expected;
    const auto actual_plants = reused.append_spans(shape, layer, actual);
    const auto expected_plants = fresh.append_spans(shape, layer, expected);
    CHECK(std::ranges::equal(actual_plants, expected_plants));
    const auto fields = [](const point_caster_span& span) {
        return std::tie(span.run, span.first, span.count, span.kind);
    };
    CHECK(std::ranges::equal(actual, expected, {}, fields, fields));
}

} // namespace

TEST_SUITE("RenderPointShadows") {
    TEST_CASE("A lamp signature is classified again when the rounding of the thread changes") {
        const khaoz::test::RestoreFpEnvironment restore;
        lamp_scene scene;
        scene.lights[0].light.position_radius[3] = 1.0F;
        scene.rigid.shadow_sources[1].transform[12] = 1.5F;
        scene.rigid.shadow_sources[1].transform[13] = 0.0001F;
        const auto signature = [&](point_shadow_casters& casters) {
            auto request = make_point_shadow_request(scene.lights[0], scene.view);
            scene.collect(casters);
            casters.classify(request);
            return request.signature;
        };
        point_shadow_casters reused;
        const auto nearest = [&] {
            const fp::FpScope to_nearest;
            return signature(reused);
        }();

        khaoz::test::set_upward_with_flush();
        point_shadow_casters fresh;
        const auto upward = signature(fresh);
        CHECK(upward != nearest);
        CHECK(signature(reused) == upward);
    }

    TEST_CASE("Persistent lamp signatures match a fresh schedule through caster and lamp edits") {
        lamp_scene scene;
        point_shadow_casters reused;
        point_shadow_schedule actual;
        point_shadow_schedule expected;
        point_shadow_history actual_history;
        point_shadow_history expected_history;
        const auto reset_atlas = [&] {
            actual_history.slots.install(2);
            expected_history.slots.install(2);
        };
        reset_atlas();
        khaoz_render_point_shadow_settings settings{};
        settings.static_budget = 2;

        std::span<const point_shadow_source> lamps = scene.lights;
        const auto frame = [&](std::string_view edit, bool publish = true, bool skip_index = false) {
            CAPTURE(edit);
            point_shadow_casters fresh;
            scene.collect(reused);
            scene.collect(fresh);
            actual.prepare(actual_history, scene.view, settings, lamps, reused, 1, {});
            expected.prepare(expected_history, scene.view, settings, lamps, fresh, 1, {});
            REQUIRE(actual.requests().size() == lamps.size());
            REQUIRE(actual.requests().size() == expected.requests().size());
            for (std::size_t i = 0; i < actual.requests().size(); ++i) {
                const auto& a = actual.requests()[i];
                const auto& b = expected.requests()[i];
                CAPTURE(a.key);
                CHECK(a.signature == b.signature);
                CHECK(a.touches_moving == b.touches_moving);
                CHECK(a.row == b.row);
                CHECK(a.transient_row == b.transient_row);
            }
            const auto fields = [](const point_shadow_row& row) {
                return std::tie(row.request, row.row, row.layer, row.transient, row.skins);
            };
            CHECK(std::ranges::equal(actual.rows(), expected.rows(), {}, fields, fields));
            if (skip_index) {
                CHECK(reused.touch_tests() == 0);
                CHECK(fresh.touch_tests() > 0);
            }
            for (const auto& row : actual.rows())
                compare_draw_spans(reused, fresh, actual.requests()[row.request].absolute, row.layer);
            actual.finish();
            expected.finish();
            if (publish) {
                actual_history = actual.history();
                expected_history = expected.history();
            }
        };

        frame("initial");
        frame("still", true, true);
        auto& first_run = scene.rigid.runs[0];
        auto& second_run = scene.rigid.runs[1];
        auto& casters = scene.rigid.shadow_sources;
        for (int step = 0; step < 12; ++step) {
            scene.view.camera_position[0] = static_cast<float>(step);
            first_run.count += 1;
            second_run.start += 1;
            casters.insert(casters.begin(), lamp_scene::caster(100.0F + static_cast<float>(step)));
            frame("walking, distant caster enters", true, true);
            casters.erase(casters.begin());
            first_run.count -= 1;
            second_run.start -= 1;
            frame("walking, distant caster leaves", true, true);
        }

        casters[0].transform[1] = -0.0F;
        frame("prepared caster edit dropped", false);
        frame("same edited casters, old slot history");
        lamps = std::span{scene.lights}.last(1);
        casters[0].transform[1] = 0.0F;
        frame("lamp absent during edit");
        frame("lamp stays absent");
        lamps = scene.lights;
        frame("lamp returns");
        reset_atlas();
        frame("atlas reset with reusable signatures", true, true);

        casters[0].transform[3] = std::bit_cast<float>(0x7fc00003U);
        frame("NaN transform word");
        frame("unchanged NaN bits", true, true);
        casters[0].transform[3] = std::bit_cast<float>(0x7fc00005U);
        frame("changed NaN payload");
        casters[0].transform[3] = 0;
        frame("finite transform word again");

        casters[0].transform[12] = 6.5F;
        frame("caster on the lamp shell");
        auto& radius = scene.lights[0].light.position_radius[3];
        radius = std::nextafter(radius, 0.0F);
        frame("one radius bit changes shell membership");
        radius = 6;
        casters[0].transform[12] = 0;
        frame("original radius and caster position");

        scene.meshes[1].shadow_bounds.center[0] = 16.0F;
        frame("mesh bounds change with identical signature words");
        scene.meshes[1].shadow_bounds.center[0] = 0.0F;
        frame("bounds return");
        casters.back().moving = true;
        casters.back().transform[12] = 48;
        frame("mover leaves still signature");
        casters.back().transform[12] = 4;
        frame("mover alone enters the light");
        casters.back().moving = false;
        frame("mover becomes still");
        scene.lights[0].light.shadow_key = 0;
        frame("keyless lamp");
        frame("keyless lamp repeated");
        CHECK(reused.touch_tests() > 0);
        scene.lights[0].light.shadow_key = 1;
        frame("lamp has a key again");

        uint32_t seed = 0x586f8c42U;
        const auto random = [&] {
            seed = seed * 1664525U + 1013904223U;
            return seed >> 16U;
        };
        for (int round = 0; round < 5; ++round) {
            const auto offset = static_cast<float>(random() % 3U + 1U);
            const auto axis = random() % 3U;
            const auto toggle = [](float value) { return std::bit_cast<float>(std::bit_cast<uint32_t>(value) ^ 1U); };
            first_run.count += 1;
            second_run.start += 1;
            casters.insert(casters.begin() + 1, lamp_scene::caster(offset));
            frame("insert a nearby caster");
            casters.erase(casters.begin() + 1);
            first_run.count -= 1;
            second_run.start -= 1;
            frame("remove a nearby caster");
            std::swap(casters[0], casters[1]);
            frame("reorder within a run");
            std::swap(first_run, second_run);
            std::swap(scene.meshes[0], scene.meshes[1]);
            frame("swap runs");
            std::swap(first_run, second_run);
            std::swap(scene.meshes[0], scene.meshes[1]);
            casters[0].transform[12] = -offset;
            frame("move a still caster");
            casters[0].transform[0] = toggle(casters[0].transform[0]);
            frame("one transform bit");
            ++first_run.mesh_key;
            frame("change mesh key");
            casters[0].dissolve = offset / 4;
            frame("dissolve");
            casters[0].cut = !casters[0].cut;
            frame("interior cut");
            casters[0].complement = !casters[0].complement;
            frame("complement dissolve");
            casters[0].anchored = true;
            ++casters[0].anchor[axis];
            frame("rigid anchor");

            scene.set_plant(-offset);
            frame("plant transform");
            ++scene.plant.mesh.token;
            frame("plant mesh");
            ++scene.anchor.position[axis];
            scene.set_plant(-offset);
            frame("plant anchor");
            scene.plant_count = 0;
            frame("plant leaves");
            scene.plant_count = 1;
            frame("plant returns");
            ++scene.rules.interior_version;
            frame("interior version");

            auto& light = scene.lights[0].light;
            light.position_radius[axis] += 0.25F;
            frame("lamp center");
            light.position_radius[3] += 0.25F;
            frame("lamp radius");
            light.near_radius += 0.25F;
            frame("lamp near radius");
            std::ranges::fill(light.exclusion_max, offset);
            std::ranges::fill(light.exclusion_min, -offset);
            frame("lamp exclusion");
            light.exclusion_min[axis] -= 0.25F;
            frame("lamp exclusion minimum");
            light.exclusion_max[axis] += 0.25F;
            frame("lamp exclusion maximum");
            light.flags ^= KHAOZ_RENDER_POINT_LIGHT_ANCHORED;
            frame("lamp anchor mode");
            ++light.anchor_x;
            ++light.anchor_y;
            ++light.anchor_z;
            frame("lamp anchor value");
        }

        constexpr uint32_t region_size = 64;
        for (uint32_t i = 0; i < region_size; ++i)
            casters.insert(casters.begin(), lamp_scene::caster(static_cast<float>(random() % 64U) - 16.0F));
        first_run.count += region_size;
        second_run.start += region_size;
        frame("new region of still casters");
        casters.erase(casters.begin(), casters.begin() + region_size);
        first_run.count -= region_size;
        second_run.start -= region_size;
        frame("region removed");
    }
}

TEST_SUITE("RenderPointCasterIndex") {
    TEST_CASE("Steady sparse lights query only local rigid casters") {
        gpu::test::headless device;
        {
            const test::assets_fixture fixture{device.id};
            create_cube(fixture);

            constexpr std::size_t width = 40;
            constexpr float spacing = 16.0F;
            std::vector<khaoz_render_rigid_instance> instances(width * width);
            for (std::size_t x = 0; x < width; ++x)
                for (std::size_t z = 0; z < width; ++z)
                    instances[x * width + z] =
                        cube_at({static_cast<float>(x) * spacing, 0.5F, static_cast<float>(z) * spacing});
            constexpr uint32_t lights = 8;
            std::array<point_shadow_source, lights> sources{};
            for (uint32_t i = 0; i < lights; ++i) {
                auto& source = sources[i];
                source.index = i;
                source.light.shadow_key = i + 1;
                source.light.shadow_mode = KHAOZ_RENDER_POINT_SHADOW_STATIC;
                source.light.position_radius[0] = static_cast<float>(5 * i + 3) * spacing;
                source.light.position_radius[1] = 3.0F;
                source.light.position_radius[2] = static_cast<float>(4 * i + 1) * spacing;
                source.light.position_radius[3] = 6.0F;
            }
            khaoz_render_point_shadow_settings settings{};
            settings.enabled = 1;
            settings.static_budget = lights;
            const khaoz_render_frame_view view{};
            packed_rigid_instances rigid;
            rigid.pack(std::as_bytes(std::span{instances}), view, {}, true);
            const auto& assets = test::resolve(fixture.renderer).assets;
            point_shadow_casters casters;
            recording_meshes meshes;
            meshes.resolve(rigid, assets);
            casters.collect(rigid, {}, assets, meshes, {});
            point_shadow_history history;
            history.slots.install(lights);
            point_shadow_schedule schedule;
            schedule.prepare(history, view, settings, sources, casters, 0, {});
            schedule.finish();
            REQUIRE(schedule.rows().size() == lights);
            CHECK(casters.touch_tests() >= lights);
            CHECK(casters.touch_tests() <= lights * 9);

            history = schedule.history();
            meshes.resolve(rigid, assets);
            casters.collect(rigid, {}, assets, meshes, {});
            schedule.prepare(history, view, settings, sources, casters, 0, {});
            schedule.finish();
            CHECK(schedule.rows().empty());
            CHECK(schedule.diagnostics.shadowed_lights == lights);
            CHECK(casters.touch_tests() == 0);

            // Another interior field cuts the same casters differently.
            meshes.resolve(rigid, assets);
            casters.collect(rigid, {}, assets, meshes, {.interior_version = 1});
            schedule.prepare(history, view, settings, sources, casters, 0, {});
            schedule.finish();
            CHECK(schedule.rows().size() == lights);
        }
        device.verify_and_close();
    }

    TEST_CASE("A base row holds a skin only while it still holds what moved") {
        struct frame_case {
            bool moves;
            bool skin;
            float light_x;
            uint32_t fallbacks;
            uint32_t transitions;
            uint32_t rebuilds;
        };
        // No transient row exists, so each frame shows what the base row does alone.
        constexpr std::array cases{
            frame_case{true, true, 0, 1, 0, 0},   frame_case{false, true, 0, 1, 0, 0},
            frame_case{false, false, 0, 0, 1, 0}, frame_case{false, true, 0, 0, 0, 0},
            frame_case{false, true, 1, 0, 0, 1},
        };
        gpu::test::headless device;
        {
            const test::assets_fixture fixture{device.id};
            create_cube(fixture);
            auto mover = cube_at({0, 0.5F, 0});
            mover.flags |= KHAOZ_RENDER_RIGID_DYNAMIC_SHADOW;
            point_shadow_source source{.index = 2, .light = {}};
            source.light.shadow_key = 1;
            source.light.shadow_mode = KHAOZ_RENDER_POINT_SHADOW_STATIC;
            source.light.position_radius[1] = 3.0F;
            source.light.position_radius[3] = 6.0F;
            khaoz_render_point_shadow_settings settings{};
            settings.enabled = 1;
            settings.static_budget = 1;
            const khaoz_render_frame_view view{};
            point_shadow_history history;
            history.slots.install(1);
            point_shadow_schedule schedule;
            point_shadow_casters casters;
            recording_meshes meshes;
            for (std::size_t frame = 0; frame < cases.size(); ++frame) {
                CAPTURE(frame);
                const auto& expected = cases.at(frame);
                source.light.position_radius[0] = expected.light_x;
                packed_rigid_instances rigid;
                rigid.pack(std::as_bytes(std::span{&mover, expected.moves ? 1U : 0U}), view, {}, true);
                const auto& assets = test::resolve(fixture.renderer).assets;
                meshes.resolve(rigid, assets);
                casters.collect(rigid, {}, assets, meshes, {});
                schedule.prepare(history, view, settings, std::span{&source, 1}, casters, 0,
                                 std::span{&source.index, expected.skin ? 1U : 0U});
                schedule.finish();
                history = schedule.history();

                const auto& counts = schedule.diagnostics;
                CHECK(counts.rigid_fallback_rows == expected.fallbacks);
                CHECK(counts.rigid_transition_rows == expected.transitions);
                CHECK(counts.static_rebuilds == expected.rebuilds);
                const auto& rows = schedule.rows();
                REQUIRE(rows.size() == expected.fallbacks + expected.transitions + expected.rebuilds);
                for (const auto& row : rows) {
                    CHECK(row.skins == (expected.fallbacks != 0));
                    CHECK(row.layer == (row.skins ? point_caster_layer::all : point_caster_layer::still));
                }
            }
        }
        device.verify_and_close();
    }
}

} // namespace khaoz::render
