#include "render/point_shadow_schedule.hpp"
#include "render_assets_fixture.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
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

} // namespace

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

            history = schedule.history();
            meshes.resolve(rigid, assets);
            casters.collect(rigid, {}, assets, meshes, {});
            schedule.prepare(history, view, settings, sources, casters, 0, {});
            schedule.finish();
            CHECK(schedule.rows().empty());
            CHECK(schedule.diagnostics.shadowed_lights == lights);
            CHECK(casters.touch_tests() >= lights);
            CHECK(casters.touch_tests() <= lights * 9);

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
