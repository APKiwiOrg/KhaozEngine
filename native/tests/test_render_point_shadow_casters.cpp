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

TEST_SUITE("RenderPointCasterIndex") {
    TEST_CASE("Steady sparse lights query only local rigid casters") {
        gpu::test::headless device;
        {
            const test::assets_fixture fixture{device.id};
            test::register_rigid(fixture.renderer, false, test::rigid_reflection());
            const khaoz_assets_material_desc material_desc{sizeof(material_desc), KHAOZ_ASSETS_DESCRIPTOR_VERSION, 0,
                                                           0.0F};
            khaoz_render_resource_token material{};
            test::ok(khaoz_assets_material_create(fixture.renderer, &material_desc, &material, nullptr));
            std::array<std::array<float, 16>, 3> vertices{};
            vertices[0][0] = vertices[0][1] = vertices[0][2] = -0.5F;
            vertices[1][0] = vertices[1][1] = vertices[1][2] = 0.5F;
            auto mesh_desc = test::mesh_request(material);
            mesh_desc.vertices = vertices.data();
            khaoz_render_resource_token mesh{};
            test::ok(khaoz_assets_mesh_create(fixture.renderer, &mesh_desc, &mesh, nullptr));

            constexpr std::size_t width = 40;
            constexpr float spacing = 16.0F;
            constexpr std::array<float, 16> identity{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1};
            std::vector<khaoz_render_rigid_instance> instances(width * width);
            for (std::size_t x = 0; x < width; ++x) {
                for (std::size_t z = 0; z < width; ++z) {
                    auto& rigid = instances[x * width + z];
                    rigid.mesh_key = test::first_mesh_key;
                    rigid.flags = KHAOZ_RENDER_RIGID_CASTS_SHADOWS;
                    std::ranges::copy(identity, rigid.transform);
                    rigid.transform[12] = static_cast<float>(x) * spacing;
                    rigid.transform[13] = 0.5F;
                    rigid.transform[14] = static_cast<float>(z) * spacing;
                }
            }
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
            casters.collect(rigid, assets, false);
            point_shadow_history history;
            history.slots.install(lights);
            point_shadow_schedule schedule;
            schedule.prepare(history, view, settings, sources, casters, 0);
            schedule.finish();
            REQUIRE(schedule.rows().size() == lights);

            history = schedule.history();
            casters.collect(rigid, assets, false);
            schedule.prepare(history, view, settings, sources, casters, 0);
            schedule.finish();
            CHECK(schedule.rows().empty());
            CHECK(schedule.diagnostics.shadowed_lights == lights);
            CHECK(casters.touch_tests() >= lights);
            CHECK(casters.touch_tests() <= lights * 9);
        }
        device.verify_and_close();
    }
}

} // namespace khaoz::render
