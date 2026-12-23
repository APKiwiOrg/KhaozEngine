#include "render/frame_packet.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <iterator>
#include <optional>
#include <span>
#include <vector>

namespace {

using namespace khaoz::render;

constexpr uint64_t live_mesh = 7;
constexpr uint32_t mesh_bones = 2;
constexpr uint32_t casts = KHAOZ_RENDER_RIGID_CASTS_SHADOWS;
constexpr uint32_t off_camera = casts | KHAOZ_RENDER_RIGID_MAIN_PASS_CULLED;
constexpr frame_vec3 origin{64.0F, 0.0F, -32.0F};

rest_pose two_vertices(float index) {
    std::array<std::array<float, 24>, 2> vertices{};
    for (std::size_t vertex = 0; vertex < vertices.size(); ++vertex) {
        vertices[vertex][0] = static_cast<float>(vertex + 1);
        vertices[vertex][16] = 1.0F;
    }
    vertices[1][12] = index;
    return rest_pose{std::as_bytes(std::span{vertices})};
}

struct skin_stage {
    rest_pose rest = two_vertices(0.0F);
    std::vector<khaoz_render_skinned_instance> rows;
    std::vector<khaoz_render_bone_matrix> bones;
    std::vector<point_shadow_source> lights;
    frame_packet packet;
    skin_scene scene{{&rest,
                      [](const void* context, uint64_t key) noexcept -> std::optional<skinned_mesh_facts> {
                          if (key != live_mesh)
                              return std::nullopt;
                          return skinned_mesh_facts{
                              mesh_bones, 0.25F, {{0.5F, 1.0F, -0.25F}, 1.25F}, static_cast<const rest_pose*>(context)};
                      }},
                     {},
                     true};
    packed_skins packed;

    skin_stage() {
        std::ranges::copy(origin, std::begin(packet.view.render_origin));
        std::ranges::copy(origin, std::begin(packet.view.camera_position));
        packet.point_shadow.dynamic_budget = 1;
        packet.skinning.fused_transforms = 1;
    }

    khaoz_render_skinned_instance& add(frame_vec3 position, uint32_t flags) {
        khaoz_render_skinned_instance row{};
        row.mesh_key = live_mesh;
        const auto world = position + origin;
        const std::array transform{0.6F, 0.0F, -0.8F, 0.0F, 0.0F,     2.0F,     0.0F,     0.0F,
                                   0.4F, 0.0F, 0.3F,  0.0F, world[0], world[1], world[2], 1.0F};
        std::ranges::copy(transform, std::begin(row.transform));
        row.flags = flags;
        row.first_bone = static_cast<uint32_t>(bones.size());
        row.bone_count = mesh_bones;
        bones.resize(bones.size() + mesh_bones);
        bones[row.first_bone].matrix[0] = static_cast<float>(row.first_bone);
        return rows.emplace_back(row);
    }

    khaoz_render_point_light& add_light(frame_vec3 position, uint32_t mode) {
        auto& source = lights.emplace_back(point_shadow_source{static_cast<uint32_t>(lights.size()), {}});
        std::ranges::copy(position + origin, std::begin(source.light.position_radius));
        source.light.position_radius[3] = 6.0F;
        source.light.shadow_mode = mode;
        return source.light;
    }

    void pack() {
        packet.skins = std::as_bytes(std::span{rows});
        packet.bone_palette = std::as_bytes(std::span{bones});
        packed.pack(packet, lights, scene);
    }
};

cascade_matrix cascade_from_above(float x) {
    return {0.1F, 0.0F, 0.0F, 0.0F, 0.0F, 0.0F, -0.025F, 0.0F, 0.0F, 0.1F, 0.0F, 0.0F, -0.1F * x, 0.0F, 0.5F, 1.0F};
}

} // namespace

TEST_SUITE("RenderSkinnedPacker") {
    // Masks and sphere bits come from Scene3D.ClassifySkinnedVisibility and PointShadowCasterSphere.
    TEST_CASE("ACasterIsKeptForEachCascadeThatSeesItAndANearPlaneNeverHidesIt") {
        struct cascade_case {
            frame_vec3 position;
            uint8_t mask;
            std::array<uint32_t, 3> center;
        };
        constexpr std::array cases{
            cascade_case{{0.0F, 0.0F, 0.0F}, 1, {0x42806666, 0x40000000, 0xc201e666}},
            cascade_case{{13.5F, 0.0F, 0.0F}, 3, {0x429b6666, 0x40000000, 0xc201e666}},
            cascade_case{{13.6F, 0.0F, 0.0F}, 2, {0x429b9999, 0x40000000, 0xc201e666}},
            cascade_case{{0.0F, 100.0F, 0.0F}, 1, {0x42806666, 0x42cc0000, 0xc201e666}},
            cascade_case{{0.0F, -25.5F, 0.0F}, 1, {0x42806666, 0xc1bc0000, 0xc201e666}},
            cascade_case{{0.0F, -26.0F, 0.0F}, 0, {}},
            cascade_case{{0.0F, 0.0F, 14.2F}, 1, {0x42806666, 0x40000000, 0xc1923333}},
            cascade_case{{0.0F, 0.0F, 14.3F}, 0, {}},
            cascade_case{{-13.9F, 0.0F, 0.0F}, 1, {0x42493333, 0x40000000, 0xc201e666}},
            cascade_case{{-14.0F, 0.0F, 0.0F}, 0, {}},
        };
        for (const auto& row : cases) {
            CAPTURE(row.position[0]);
            CAPTURE(row.position[1]);
            CAPTURE(row.position[2]);
            skin_stage stage;
            stage.scene.cascades = {.matrices = {cascade_from_above(0.0F), cascade_from_above(20.0F)}, .count = 2};
            stage.add(row.position, off_camera);
            stage.pack();
            REQUIRE(stage.packed.skins.size() == static_cast<std::size_t>(row.mask != 0));
            if (row.mask == 0)
                continue;
            const auto& skin = stage.packed.skins.front();
            CHECK(skin.cascades == row.mask);
            CHECK(std::bit_cast<std::array<uint32_t, 3>>(skin.sphere.center) == row.center);
            CHECK(skin.sphere.radius == 3.75F);
        }
    }

    TEST_CASE("APointLightKeepsACasterThatTouchesItsShadowingShell") {
        struct shell_case {
            float x;
            float near_radius;
            bool box;
            bool seen;
        };
        constexpr std::array cases{
            shell_case{9.7F, 0.0F, false, true},  shell_case{9.8F, 0.0F, false, false},
            shell_case{0.2F, 4.0F, false, false}, shell_case{0.3F, 4.0F, false, true},
            shell_case{0.0F, 0.0F, true, false},  shell_case{0.3F, 0.0F, true, true},
        };
        constexpr frame_vec3 rest{0.2F, 2.0F, -0.475F};
        for (const auto& row : cases) {
            CAPTURE(row.x);
            CAPTURE(row.near_radius);
            skin_stage stage;
            auto& light = stage.add_light(rest, KHAOZ_RENDER_POINT_SHADOW_STATIC);
            light.near_radius = row.near_radius;
            for (std::size_t axis = 0; row.box && axis < rest.size(); ++axis) {
                light.exclusion_min[axis] = rest[axis] + origin[axis] - 4.0F;
                light.exclusion_max[axis] = rest[axis] + origin[axis] + 4.0F;
            }
            stage.add({row.x, 0.0F, 0.0F}, off_camera);
            stage.pack();
            CHECK(stage.packed.skins.size() == static_cast<std::size_t>(row.seen));
        }
    }

    TEST_CASE("AStaticLightNeedsItsAtlasAndTheNearestDynamicLightsShareTheBudget") {
        skin_stage stage;
        stage.add_light({4.0F, 0.0F, 0.0F}, KHAOZ_RENDER_POINT_SHADOW_DYNAMIC);
        stage.add_light({1.0F, 0.0F, 0.0F}, KHAOZ_RENDER_POINT_SHADOW_DYNAMIC);
        stage.add_light({0.0F, 0.0F, 0.0F}, KHAOZ_RENDER_POINT_SHADOW_STATIC);
        stage.add({}, off_camera);
        stage.add({}, KHAOZ_RENDER_RIGID_MAIN_PASS_CULLED);
        stage.pack();
        REQUIRE(stage.packed.skins.size() == 1);
        CHECK(std::ranges::equal(stage.packed.lights_of(stage.packed.skins.front()), std::array{2U, 1U}));

        stage.scene.point_atlas = false;
        stage.pack();
        REQUIRE(stage.packed.skins.size() == 1);
        CHECK(std::ranges::equal(stage.packed.lights_of(stage.packed.skins.front()), std::array{1U}));

        stage.packet.point_shadow.dynamic_budget = 0;
        stage.pack();
        CHECK(stage.packed.skins.empty());
    }

    TEST_CASE("KeptSkinsTakeCompactSlotsOfTheirArmAndTheCountsLeaveShadowOnlyOnesOut") {
        skin_stage stage;
        stage.scene.cascades = {.matrices = {cascade_from_above(0.0F)}, .count = 1};
        const auto add_colored = [&](uint32_t flags) -> khaoz_render_skinned_instance& {
            auto& row = stage.add({1.0F, 2.0F, 3.0F}, flags);
            std::ranges::copy(std::array{0.1F, 0.2F, 0.3F, 0.4F}, std::begin(row.tint));
            std::ranges::copy(std::array{0.5F, 0.6F, 0.7F, 0.0F}, std::begin(row.emissive));
            std::ranges::copy(std::array{0.9F, 0.8F, 0.7F, 1.0F}, std::begin(row.dissolve_edge_color));
            row.specular = 0.25F;
            row.shininess = 32.0F;
            row.dissolve_edge_width = 0.125F;
            return row;
        };
        constexpr frame_vec3 far{500.0F, 0.0F, 0.0F};
        stage.add(far, off_camera);
        add_colored(casts);
        stage.add({}, casts).mesh_key = live_mesh + 1;
        auto& eroding = add_colored(off_camera | KHAOZ_RENDER_RIGID_INVERT_SHADOW_DISSOLVE);
        eroding.dissolve = 0.375F;
        eroding.dissolve_complement = 1.0F;
        stage.add(far, casts | KHAOZ_RENDER_RIGID_SHADOW_ONLY);
        stage.add({}, casts | KHAOZ_RENDER_RIGID_SHADOW_ONLY);
        stage.pack();

        const auto& packed = stage.packed;
        CHECK(packed.drawn_count == 1);
        CHECK(packed.culled_count == 2);
        REQUIRE(packed.skins.size() == 3);
        REQUIRE(packed.headers.size() == 3);
        CHECK(packed.skins[0].main_pass);
        CHECK(packed.skins[0].kind == shadow_cast_kind::opaque);
        CHECK_FALSE(packed.skins[1].main_pass);
        CHECK(packed.skins[1].dissolving);
        CHECK(packed.skins[1].kind == shadow_cast_kind::dissolving_inverted);
        CHECK_FALSE(packed.skins[2].main_pass);

        std::array<float, 64> expected{0.6F, 0.0F, -0.8F, 0.0F, 0.0F,  2.0F,  0.0F,  0.0F, 0.4F, 0.0F,
                                       0.3F, 0.0F, 1.0F,  2.0F, 3.0F,  1.0F,  0.1F,  0.2F, 0.3F, 0.4F,
                                       0.5F, 0.6F, 0.7F,  0.0F, 0.25F, 32.0F, 0.25F, 0.0F, 1.0F};
        CHECK(std::bit_cast<std::array<float, 64>>(packed.headers[0]) == expected);
        std::ranges::copy(std::array{0.9F, 0.8F, 0.7F, 1.0F}, expected.begin() + 20);
        std::ranges::copy(std::array{1.0F, 1.0F, 0.375F, 0.125F}, expected.begin() + 28);
        CHECK(std::bit_cast<std::array<float, 64>>(packed.headers[1]) == expected);

        for (uint32_t kept = 0; kept < 3; ++kept) {
            CAPTURE(kept);
            const auto& skin = packed.skins[kept];
            REQUIRE(skin.first_bone == kept * mesh_bones);
            CHECK(skin.bone_count == mesh_bones);
            CHECK(packed.bones[skin.first_bone].matrix[0] == static_cast<float>((2 * kept + 1) * mesh_bones));
        }
        CHECK(packed.instances.empty());
        CHECK(packed.vertices.empty());

        stage.packet.skinning.cpu_skinning = 1;
        stage.pack();
        CHECK(packed.headers.empty());
        REQUIRE(packed.instances.size() == 3);
        std::ranges::copy(std::array{1.0F, 0.375F, 0.125F, 1.0F}, expected.begin() + 28);
        CHECK(std::ranges::equal(std::bit_cast<std::array<float, 32>>(packed.instances[1]),
                                 std::span{expected}.first<32>()));
        const auto count = stage.rest.vertices().size();
        REQUIRE(packed.vertices.size() == 3 * count);
        for (uint32_t kept = 0; kept < 3; ++kept) {
            CAPTURE(kept);
            const auto& skin = packed.skins[kept];
            REQUIRE(skin.first_vertex == kept * count);
            std::array<deformed_vertex, 2> posed{};
            deform_skin(stage.rest, std::span{packed.bones}.subspan(skin.first_bone, mesh_bones), true, posed);
            CHECK(std::ranges::equal(std::as_bytes(std::span{packed.vertices}.subspan(skin.first_vertex, count)),
                                     std::as_bytes(std::span{posed})));
        }

        stage.packet.skins = {};
        stage.packed.pack(stage.packet, {}, stage.scene);
        CHECK(packed.instances.empty());
        CHECK(packed.vertices.empty());
    }

    TEST_CASE("OnlyAKeptSkinOfTheCpuArmIsHeldToItsPalette") {
        skin_stage stage;
        stage.rest = two_vertices(static_cast<float>(KHAOZ_RENDER_MAX_SKIN_BONES));
        stage.add({}, KHAOZ_RENDER_RIGID_MAIN_PASS_CULLED);
        stage.packet.skinning.cpu_skinning = 1;
        stage.pack();
        CHECK_FALSE(stage.packed.unposable);

        stage.add({}, 0);
        stage.pack();
        const auto refused = stage.packed.unposable.value_or(unposable_skin{});
        CHECK(refused.mesh_key == live_mesh);
        CHECK(refused.vertex == 1);
        CHECK(stage.packed.vertices.empty());

        stage.packet.skinning.cpu_skinning = 0;
        stage.pack();
        CHECK_FALSE(stage.packed.unposable);
        CHECK(stage.packed.headers.size() == 1);
    }

    TEST_CASE("OnlyALiveSkinThatWouldCastDeformOnTheCpuOrMoveIsRefused") {
        enum class part : uint8_t { none, cascades, point_light, cpu, motion, maps, declared };
        struct refusal_case {
            part extra;
            uint32_t flags;
            bool refused;
            uint64_t mesh{live_mesh};
        };
        constexpr uint32_t shadow_only = casts | KHAOZ_RENDER_RIGID_SHADOW_ONLY;
        constexpr std::array cases{
            refusal_case{part::none, casts, false},
            refusal_case{part::none, shadow_only, false},
            refusal_case{part::maps, casts, false},
            refusal_case{part::cascades, casts, true},
            refusal_case{part::cascades, off_camera, true},
            refusal_case{part::cascades, shadow_only, true},
            refusal_case{part::cascades, 0, false},
            refusal_case{part::cascades, casts, false, live_mesh + 1},
            refusal_case{part::point_light, casts, true},
            refusal_case{part::point_light, 0, false},
            refusal_case{part::cpu, 0, true},
            refusal_case{part::cpu, 0, false, live_mesh + 1},
            refusal_case{part::motion, 0, true},
            refusal_case{part::motion, 0, false, live_mesh + 1},
            refusal_case{part::declared, 0, true, live_mesh + 1},
        };
        for (const auto& row : cases) {
            CAPTURE(static_cast<uint32_t>(row.extra));
            CAPTURE(row.flags);
            CAPTURE(row.mesh);
            skin_stage stage;
            // Far from every cascade and lamp, where a casting skin still makes managed redraw the maps.
            stage.add({500.0F, 0.0F, 0.0F}, row.flags).mesh_key = row.mesh;
            auto& packet = stage.packet;
            packet.skins = std::as_bytes(std::span{stage.rows});
            packet.bone_palette = std::as_bytes(std::span{stage.bones});
            khaoz_render_point_light light{};
            light.shadow_mode = KHAOZ_RENDER_POINT_SHADOW_DYNAMIC;
            light.position_radius[3] = 6.0F;
            switch (row.extra) {
            case part::cascades:
                packet.shadow.effective_mode = KHAOZ_RENDER_SHADOW_MAP;
                packet.shadow.resolution = 256;
                packet.shadow.cascade_count = 1;
                break;
            case part::point_light:
                packet.point_shadow.enabled = 1;
                packet.point_shadow.face_resolution = 64;
                packet.point_shadow.row_floor = 2;
                packet.point_shadow.projection_scale = 1.0F;
                packet.point_lights = std::as_bytes(std::span{&light, 1});
                break;
            case part::cpu:
                packet.skinning.cpu_skinning = 1;
                break;
            case part::motion:
                packet.quality.flags = KHAOZ_RENDER_QUALITY_MOTION;
                packet.temporal.display_over_internal = 1.0F;
                break;
            case part::maps:
                packet.required_features = UINT64_C(1) << (KHAOZ_RENDER_FEATURE_MATERIAL_MAPS - 1U);
                break;
            case part::declared:
                packet.required_features = UINT64_C(1) << (KHAOZ_RENDER_FEATURE_SKINNING - 1U);
                break;
            case part::none:
                break;
            }
            prepared_frame prepared;
            packet.pack(prepared, KHAOZ_GPU_BACKEND_VULKAN, {}, {}, nullptr, stage.scene);
            const uint32_t expected = row.refused ? uint32_t{KHAOZ_RENDER_FEATURE_SKINNING} : 0U;
            CHECK(prepared.first_unported_feature() == expected);
        }
    }
}
