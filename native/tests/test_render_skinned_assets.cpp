#include "render_assets_fixture.hpp"

namespace {

using namespace khaoz::render;
using namespace khaoz::render::test;

constexpr auto displaced_vertices = [] {
    std::array<std::byte, size_t{96} * 2> bytes{};
    bytes.front() = std::byte{0x17};
    bytes.back() = std::byte{0x2a};
    return bytes;
}();

khaoz_assets_skinned_mesh_desc view_request(khaoz_render_resource_token source, khaoz_render_resource_token material,
                                            uint64_t key) {
    auto desc = skin_request(material, key);
    desc.source = source;
    desc.vertices = nullptr;
    desc.vertex_count = desc.vertex_stride = desc.vertex_bytes = 0;
    desc.indices = skin_indices.data() + 3;
    desc.index_count = 3;
    desc.index_bytes = 3 * sizeof(uint16_t);
    return desc;
}

khaoz_render_resource_token create_material(const assets_fixture& scene, float cutoff) {
    const auto desc = material_request(0, cutoff);
    khaoz_render_resource_token material{};
    ok(khaoz_assets_material_create(scene.renderer, &desc, &material, nullptr));
    return material;
}

khaoz_render_resource_token create_skin(const assets_fixture& scene, const khaoz_assets_skinned_mesh_desc& desc) {
    khaoz_render_resource_token mesh{};
    ok(khaoz_assets_skinned_mesh_create(scene.renderer, &desc, &mesh, nullptr));
    return mesh;
}

void expect_in_use(const assets_fixture& scene, khaoz_render_resource_token token, uint64_t references) {
    khaoz_render_refusal refusal{};
    CHECK(khaoz_assets_release(scene.renderer, token, &refusal) == KHAOZ_ERROR_WRONG_OWNER);
    CHECK(refusal.reason == KHAOZ_ASSETS_REASON_IN_USE);
    CHECK(refusal.expected == references);
    CHECK(refusal.actual == token);
}

struct expected_refusal {
    khaoz_status status;
    uint32_t reason;
    uint32_t field;
};

TEST_SUITE("RenderSkinnedAssets") {
    TEST_CASE("ViewsDrawTheirSourcesVerticesWithTheirOwnMaterialIndicesAndLifetime") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            register_rigid(scene.renderer, false, rigid_reflection());
            auto& state = resolve(scene.renderer);
            const auto material = create_material(scene, .25F);
            const auto other = create_material(scene, .75F);

            const auto source = create_skin(scene, skin_request(material));
            const auto drawn = present(state.assets.skinned_mesh_for_packet(first_skin_key));
            CHECK(drawn.bone_count == skin_bones);
            CHECK(drawn.index_count == 6);
            CHECK(drawn.index_format == gfx::index_format::uint16);
            CHECK(drawn.alpha_cutoff == .25F);
            CHECK(drawn.bounds.radius == 4);
            CHECK(drawn.rigid_set.id() != 0);
            expect_buffer(state.gpu, drawn.vertices, rest_vertices);
            expect_buffer(state.gpu, drawn.indices, std::as_bytes(std::span{skin_indices}));

            const auto view = create_skin(scene, view_request(source, other, first_skin_key + 1));
            const auto shared = present(state.assets.skinned_mesh_for_packet(first_skin_key + 1));
            CHECK(shared.vertices.id() == drawn.vertices.id());
            CHECK(shared.rigid_set.id() != drawn.rigid_set.id());
            CHECK(shared.alpha_cutoff == .75F);
            expect_buffer(state.gpu, shared.indices, std::as_bytes(std::span{skin_indices}.last(3)));

            auto displaced_desc = view_request(source, material, first_skin_key + 2);
            displaced_desc.vertices = displaced_vertices.data();
            displaced_desc.vertex_count = 2;
            displaced_desc.vertex_stride = 96;
            displaced_desc.vertex_bytes = sizeof(displaced_vertices);
            const auto displaced = create_skin(scene, displaced_desc);
            const auto moved = present(state.assets.skinned_mesh(displaced));
            CHECK(moved.rigid_set.id() == drawn.rigid_set.id());
            expect_buffer(state.gpu, moved.vertices, displaced_vertices);

            constexpr std::array<float, 4> grown{0, 0, 0, 9};
            ok(khaoz_assets_skinned_mesh_set_bounds(scene.renderer, view, grown.data(), nullptr));
            CHECK(present(state.assets.skinned_mesh(view)).bounds.radius == 9);
            CHECK(present(state.assets.skinned_mesh(source)).bounds.radius == 4);

            ok(khaoz_assets_mesh_unpublish(scene.renderer, source, nullptr));
            CHECK_FALSE(state.assets.skinned_mesh_for_packet(first_skin_key));
            CHECK(present(state.assets.skinned_mesh_for_packet(first_skin_key + 1)).vertices.id() ==
                  drawn.vertices.id());
            expect_in_use(scene, source, 2);
            expect_in_use(scene, material, 2);
            ok(khaoz_assets_release(scene.renderer, displaced, nullptr));
            ok(khaoz_assets_release(scene.renderer, view, nullptr));
            CHECK_FALSE(state.assets.skinned_mesh_for_packet(first_skin_key + 1));
            ok(khaoz_assets_release(scene.renderer, source, nullptr));
            expect_stale_release(scene, KHAOZ_ASSETS_SKINNED_MESH, source);
            ok(khaoz_assets_release(scene.renderer, material, nullptr));
            ok(khaoz_assets_release(scene.renderer, other, nullptr));
        }
        device.verify_and_close();
    }

    TEST_CASE("ARefusedSkinnedMeshLeavesNothingBehindAndCanBeRetried") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            register_rigid(scene.renderer, false, rigid_reflection());
            auto& state = resolve(scene.renderer);
            const auto material = create_material(scene, 0);
            const auto source = create_skin(scene, skin_request(material));
            const auto view = create_skin(scene, view_request(source, material, first_skin_key + 1));
            const auto key = first_skin_key + 2;

            auto desc = skin_request(material, key);
            const auto shared = view_request(source, material, key);
            expected_refusal expected{KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD, 0};
            SUBCASE("view of a view") {
                desc = shared;
                desc.source = view;
                expected.field = KHAOZ_ASSETS_SOURCE;
            }
            SUBCASE("bone count apart from the source") {
                desc = shared;
                ++desc.bone_count;
                expected.field = KHAOZ_ASSETS_BONE_COUNT;
            }
            SUBCASE("count of shared vertices") {
                desc = shared;
                desc.vertex_count = 3;
                expected.field = KHAOZ_ASSETS_VERTEX_COUNT;
            }
            SUBCASE("no vertices without a source") {
                desc.vertices = nullptr;
                expected.field = KHAOZ_ASSETS_VERTICES;
            }
            SUBCASE("rigid vertex stride") {
                desc.vertex_stride = 64;
                expected.field = KHAOZ_ASSETS_VERTEX_STRIDE;
            }
            SUBCASE("vertex bytes") {
                desc.vertex_bytes -= 4;
                expected.field = KHAOZ_ASSETS_VERTEX_BYTES;
            }
            SUBCASE("index bytes") {
                desc.index_bytes -= 2;
                expected.field = KHAOZ_ASSETS_INDEX_BYTES;
            }
            SUBCASE("caller key") {
                desc.caller_key = 0;
                expected.field = KHAOZ_ASSETS_CALLER_KEY;
            }
            SUBCASE("duplicate key") {
                desc.caller_key = first_skin_key;
                expected.reason = KHAOZ_ASSETS_REASON_DUPLICATE_KEY;
            }
            SUBCASE("stale material") {
                desc.material = create_material(scene, 0);
                ok(khaoz_assets_release(scene.renderer, desc.material, nullptr));
                expected = {KHAOZ_ERROR_STALE_HANDLE, KHAOZ_ASSETS_REASON_STALE, 0};
            }
            SUBCASE("source of another kind") {
                desc = shared;
                desc.source = material;
                expected = {KHAOZ_ERROR_WRONG_KIND, KHAOZ_ASSETS_REASON_KIND, 0};
            }

            khaoz_render_resource_token refused = 1;
            khaoz_render_refusal refusal{};
            CHECK(khaoz_assets_skinned_mesh_create(scene.renderer, &desc, &refused, &refusal) == expected.status);
            CHECK(refused == 0);
            CHECK(refusal.reason == expected.reason);
            CHECK(refusal.block_index == expected.field);
            CHECK(refusal.block_kind == KHAOZ_ASSETS_SKINNED_MESH);
            CHECK_FALSE(state.assets.skinned_mesh_for_packet(key));
            expect_in_use(scene, source, 1);
            expect_in_use(scene, material, 2);

            const auto retried = create_skin(scene, skin_request(material, key));
            CHECK(state.assets.skinned_mesh_for_packet(key));
            for (const auto token : {retried, view, source, material})
                ok(khaoz_assets_release(scene.renderer, token, nullptr));
        }
        device.verify_and_close();
    }
}

} // namespace
