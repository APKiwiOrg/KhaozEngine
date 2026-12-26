#include "render_assets_fixture.hpp"
#include "render_skin_packet_fixture.hpp"

#include <bit>

namespace {

using namespace khaoz::render;
using namespace khaoz::render::test;

constexpr auto displaced_vertices = [] {
    std::array<std::byte, size_t{96} * 2> bytes{};
    bytes.front() = std::byte{0x17};
    bytes.back() = std::byte{0x2a};
    return bytes;
}();

struct view_links {
    khaoz_render_resource_token source;
    khaoz_render_resource_token material;
};

khaoz_assets_skinned_mesh_desc view_request(const view_links& links, uint64_t key) {
    auto desc = skin_request(links.material, key);
    desc.source = links.source;
    desc.vertices = nullptr;
    desc.vertex_count = desc.vertex_stride = desc.vertex_bytes = 0;
    desc.indices = skin_indices.data() + 3;
    desc.index_count = 3;
    desc.index_bytes = 3 * sizeof(uint16_t);
    return desc;
}

khaoz_render_resource_token create_texture(const assets_fixture& scene) {
    constexpr uint32_t texel = 0xffce4517;
    const khaoz_assets_texture_desc desc{sizeof(desc),
                                         KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                                         1,
                                         1,
                                         KHAOZ_GPU_FORMAT_RGBA8_UNORM,
                                         KHAOZ_ASSETS_MIPS_NONE,
                                         &texel,
                                         sizeof(texel)};
    khaoz_render_resource_token texture{};
    ok(khaoz_assets_texture_create(scene.renderer, &desc, &texture, nullptr));
    return texture;
}

khaoz_render_resource_token create_material(const assets_fixture& scene, float cutoff,
                                            khaoz_render_resource_token albedo = 0) {
    const auto desc = material_request(albedo, cutoff);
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
            register_model(scene.renderer, "model.skinned", false, skinned_reflection());
            auto& state = resolve(scene.renderer);
            const auto material = create_material(scene, .25F);
            const auto texture = create_texture(scene);
            const auto other = create_material(scene, .75F, texture);

            const auto source = create_skin(scene, skin_request(material));
            const auto drawn = present(state.assets.skinned_mesh_for_packet(first_skin_key));
            CHECK(drawn.bone_count == skin_bones);
            CHECK(drawn.index_count == 6);
            CHECK(drawn.index_format == gfx::index_format::uint16);
            CHECK(drawn.alpha_cutoff == .25F);
            CHECK(drawn.bounds.radius == 4);
            CHECK(drawn.rigid_set.id() != 0);
            CHECK(drawn.skinned_set.id() != 0);
            expect_buffer(state.gpu, drawn.vertices, rest_vertices);
            expect_buffer(state.gpu, drawn.indices, std::as_bytes(std::span{skin_indices}));
            CHECK(drawn.rest->vertices().size() == 3);

            const auto view = create_skin(scene, view_request({source, other}, first_skin_key + 1));
            const auto shared = present(state.assets.skinned_mesh_for_packet(first_skin_key + 1));
            CHECK(shared.vertices.id() == drawn.vertices.id());
            CHECK(shared.rest == drawn.rest);
            CHECK(shared.skinned_set.id() != drawn.skinned_set.id());
            CHECK(shared.alpha_cutoff == .75F);
            expect_buffer(state.gpu, shared.indices, std::as_bytes(std::span{skin_indices}.last(3)));

            khaoz_render_resource_token retired{};
            ok(khaoz_assets_set_anisotropy(scene.renderer, 0, &retired, nullptr));
            CHECK((retired != 0) == state.gpu.supports_sampler_anisotropy());
            CHECK((present(state.assets.skinned_mesh(view)).skinned_set.id() != shared.skinned_set.id()) ==
                  state.gpu.supports_sampler_anisotropy());
            CHECK(present(state.assets.skinned_mesh(source)).skinned_set.id() == drawn.skinned_set.id());
            if (retired != 0)
                ok(khaoz_assets_release(scene.renderer, retired, nullptr));

            auto displaced_desc = view_request({source, material}, first_skin_key + 2);
            displaced_desc.vertices = displaced_vertices.data();
            displaced_desc.vertex_count = 2;
            displaced_desc.vertex_stride = 96;
            displaced_desc.vertex_bytes = sizeof(displaced_vertices);
            const auto displaced = create_skin(scene, displaced_desc);
            const auto moved = present(state.assets.skinned_mesh(displaced));
            CHECK(moved.skinned_set.id() == drawn.skinned_set.id());
            expect_buffer(state.gpu, moved.vertices, displaced_vertices);
            REQUIRE(moved.rest->vertices().size() == 2);
            CHECK(std::bit_cast<uint32_t>(moved.rest->vertices().front().position[0]) == 0x17);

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
            ok(khaoz_assets_release(scene.renderer, texture, nullptr));
        }
        device.verify_and_close();
    }

    TEST_CASE("APacketKeyFindsNoAssetThatWasMadeAfterItsFrame") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            register_rigid(scene.renderer, false, rigid_reflection());
            register_model(scene.renderer, "model.skinned", false, skinned_reflection());
            auto& assets = resolve(scene.renderer).assets;
            const auto material = create_material(scene, .25F);
            constexpr uint64_t batch_key = 42;
            constexpr std::array<float, 24> plant{};
            khaoz_assets_foliage_patch patch{};
            patch.mesh_key = first_mesh_key;
            patch.instance_count = 1;
            const auto mesh_desc = mesh_request(material);
            const khaoz_assets_foliage_batch_desc batch_desc{sizeof(batch_desc),
                                                             KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                                                             batch_key,
                                                             plant.data(),
                                                             &patch,
                                                             1,
                                                             sizeof(plant),
                                                             1,
                                                             sizeof(patch),
                                                             0,
                                                             0,
                                                             {}};
            const auto create = [&] {
                std::array<khaoz_render_resource_token, 3> made{create_skin(scene, skin_request(material))};
                ok(khaoz_assets_mesh_create(scene.renderer, &mesh_desc, &made[1], nullptr));
                ok(khaoz_assets_foliage_batch_create(scene.renderer, &batch_desc, &made[2], nullptr));
                return made;
            };
            const auto found = [&] {
                const auto skin = assets.skinned_mesh_for_packet(first_skin_key);
                const auto mesh = assets.mesh_for_packet(first_mesh_key);
                return std::array{skin.has_value(), mesh.has_value(), assets.foliage_for_packet(batch_key).token != 0};
            };
            using all = std::array<bool, 3>;

            const auto drawn = create();
            const auto staged = stage_mesh(scene.renderer, mesh_desc);
            auto ground_desc = mesh_desc;
            ground_desc.program = KHAOZ_ASSETS_PROGRAM_GROUND_TILE;
            const auto ground = stage_mesh(scene.renderer, ground_desc);
            const auto plants = stage_batch(scene.renderer, batch_desc);
            prepared_frame frame;
            frame_packet{}.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
            {
                const asset_store::packet_hold hold{assets, frame.newest_asset};
                CHECK(found() == all{true, true, true});
            }
            for (const auto token : drawn)
                ok(khaoz_assets_release(scene.renderer, token, nullptr));
            // What was staged stood before the frame, and takes its key after it.
            const khaoz_assets_publish_desc name{
                sizeof(name), KHAOZ_ASSETS_DESCRIPTOR_VERSION, first_mesh_key, {material}};
            ok(khaoz_assets_staged_publish(scene.renderer, staged, &name, nullptr));
            CHECK(found() == all{false, true, false});
            {
                const asset_store::packet_hold hold{assets, frame.newest_asset};
                CHECK(found() == all{});
            }
            frame_packet{}.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
            {
                const asset_store::packet_hold hold{assets, frame.newest_asset};
                CHECK(found() == all{false, true, false});
            }
            ok(khaoz_assets_release(scene.renderer, staged, nullptr));
            auto ground_name = name;
            ground_name.references[0] = 0;
            ok(khaoz_assets_staged_publish(scene.renderer, ground, &ground_name, nullptr));
            auto batch_name = ground_name;
            batch_name.caller_key = batch_key;
            ok(khaoz_assets_staged_publish(scene.renderer, plants, &batch_name, nullptr));
            CHECK(found() == all{false, true, true});
            {
                const asset_store::packet_hold hold{assets, frame.newest_asset};
                CHECK(found() == all{});
            }
            for (const auto token : {ground, plants})
                ok(khaoz_assets_release(scene.renderer, token, nullptr));
            const auto later = create();
            CHECK(found() == all{true, true, true});
            {
                const asset_store::packet_hold hold{assets, frame.newest_asset};
                CHECK(found() == all{});
            }
            CHECK(found() == all{true, true, true});
            for (const auto token : later)
                ok(khaoz_assets_release(scene.renderer, token, nullptr));
            ok(khaoz_assets_release(scene.renderer, material, nullptr));
        }
        device.verify_and_close();
    }

    TEST_CASE("ARefusedSkinnedMeshLeavesNothingBehindAndCanBeRetried") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            register_rigid(scene.renderer, false, rigid_reflection());
            register_model(scene.renderer, "model.skinned", false, skinned_reflection());
            auto& state = resolve(scene.renderer);
            const auto material = create_material(scene, 0);
            const auto source = create_skin(scene, skin_request(material));
            const auto view = create_skin(scene, view_request({source, material}, first_skin_key + 1));
            const auto key = first_skin_key + 2;

            auto desc = skin_request(material, key);
            const auto shared = view_request({source, material}, key);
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

    TEST_CASE("PrepareHoldsASkinnedRowToTheBonesOfItsLiveMesh") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            register_rigid(scene.renderer, false, rigid_reflection());
            register_model(scene.renderer, "model.skinned", false, skinned_reflection());
            const auto material = create_material(scene, 0);
            const auto mesh = create_skin(scene, skin_request(material));
            skin_packet packet;
            for (auto& row : packet.rows) {
                row.mesh_key = first_skin_key;
                row.bone_count = skin_bones;
            }
            khaoz_render_prepare_results results{};
            khaoz_render_refusal refusal{};
            ok(khaoz_render_prepare(scene.renderer, &packet, sizeof(packet), &results, nullptr));
            const auto digest = results.packet_digest;

            --packet.rows[1].bone_count;
            CHECK(khaoz_render_prepare(scene.renderer, &packet, sizeof(packet), &results, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_RENDER_REASON_SKIN_BONE_COUNT);
            CHECK(refusal.expected == skin_bones);
            CHECK(refusal.descriptor_value == 1);

            // A stale key skips its draw, so nothing holds its row to a mesh.
            ok(khaoz_assets_release(scene.renderer, mesh, nullptr));
            ok(khaoz_render_prepare(scene.renderer, &packet, sizeof(packet), &results, nullptr));
            CHECK(results.packet_digest != digest);
            ok(khaoz_assets_release(scene.renderer, material, nullptr));
        }
        device.verify_and_close();
    }

    TEST_CASE("SkinnedMeshRequiresACompleteSkinnedProgram") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            register_rigid(scene.renderer, false, rigid_reflection());
            auto reflected = skinned_reflection();
            uint32_t reason = KHAOZ_ASSETS_REASON_PROGRAM_LAYOUT;
            SUBCASE("absent") { reason = KHAOZ_ASSETS_REASON_PROGRAM_REQUIRED; }
            SUBCASE("missing binding") {
                register_model(scene.renderer, "model.skinned", false, std::span{reflected}.first(12));
            }
            SUBCASE("other kind") {
                reflected[4].kind = KHAOZ_GPU_RESOURCE_SAMPLER;
                reflected[4].metal_namespace = KHAOZ_GPU_METAL_NAMESPACE_SAMPLER;
                register_model(scene.renderer, "model.skinned", false, reflected);
            }

            const auto material = create_material(scene, 0);
            const auto desc = skin_request(material);
            khaoz_render_resource_token mesh = 1;
            khaoz_render_refusal refusal{};
            CHECK(khaoz_assets_skinned_mesh_create(scene.renderer, &desc, &mesh, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
            CHECK(refusal.reason == reason);
            CHECK(refusal.block_kind == KHAOZ_ASSETS_SKINNED_MESH);
            CHECK(mesh == 0);
            if (reason == KHAOZ_ASSETS_REASON_PROGRAM_REQUIRED) {
                register_model(scene.renderer, "model.skinned", false, reflected);
                ok(khaoz_assets_release(scene.renderer, create_skin(scene, desc), nullptr));
            }
            ok(khaoz_assets_release(scene.renderer, material, nullptr));
        }
        device.verify_and_close();
    }
}

} // namespace
