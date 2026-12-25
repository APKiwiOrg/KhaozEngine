#include "render_assets_fixture.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>

namespace {

using namespace khaoz::render;
using namespace khaoz::render::test;

constexpr uint64_t batch_key = 42;
constexpr uint64_t huge = uint64_t{1} << 32U;
constexpr float infinite = std::numeric_limits<float>::infinity();
constexpr float not_a_number = std::numeric_limits<float>::quiet_NaN();

bool same_bytes(const auto& left, const auto& right) {
    return std::ranges::equal(std::as_bytes(left), std::as_bytes(right));
}

struct batch_request {
    std::array<std::array<float, 24>, 3> instances{};
    std::array<khaoz_assets_foliage_patch, 2> patches{};

    batch_request() {
        for (std::size_t index = 0; index < instances.size(); ++index)
            instances.at(index).fill(static_cast<float>(index) + 0.5F);
        patches[0].mesh_key = first_mesh_key;
        patches[0].instance_count = 1;
        patches[1].mesh_key = first_mesh_key + 1;
        patches[1].first_instance = 1;
        patches[1].instance_count = 2;
        patches[1].flags = KHAOZ_ASSETS_FOLIAGE_CASTS_SHADOWS | KHAOZ_ASSETS_FOLIAGE_CUSTOM_MOTION;
    }

    [[nodiscard]] khaoz_assets_foliage_batch_desc desc(uint64_t key = batch_key) const {
        return {sizeof(khaoz_assets_foliage_batch_desc),
                KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                key,
                instances.data(),
                patches.data(),
                static_cast<uint32_t>(instances.size()),
                sizeof(instances),
                static_cast<uint32_t>(patches.size()),
                sizeof(patches)};
    }
};

} // namespace

TEST_SUITE("RenderAssets") {
    TEST_CASE("ABatchIsFoundByItsKeyWhilePublishedAndKeepsItsInstancesUntilItsRelease") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            auto& state = resolve(scene.renderer);
            const auto& store = state.assets.foliage();
            const auto lookup = store.lookup();
            khaoz_render_resource_token first{}, second{};
            khaoz_render_refusal refusal{};
            using bounds = std::array<uint64_t, 2>;
            const auto refuses = [&](auto edit, khaoz_assets_field field) {
                batch_request request;
                auto desc = request.desc();
                edit(request, desc);
                refusal = {};
                CHECK(khaoz_assets_foliage_batch_create(scene.renderer, &desc, &first, &refusal) ==
                      KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(first == 0);
                CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD);
                CHECK(refusal.block_kind == KHAOZ_ASSETS_FOLIAGE_BATCH);
                CHECK(refusal.block_index == field);
                return bounds{refusal.expected, refusal.actual};
            };
            const auto bits = [](float value) { return uint64_t{std::bit_cast<uint32_t>(value)}; };
            CHECK(refuses([](auto&, auto& desc) { desc.caller_key = 0; }, KHAOZ_ASSETS_CALLER_KEY) == bounds{1, 0});
            CHECK(refuses([](auto&, auto& desc) { desc.instances = nullptr; }, KHAOZ_ASSETS_INSTANCES) == bounds{1, 0});
            CHECK(refuses([](auto&, auto& desc) { desc.instance_count = 0; }, KHAOZ_ASSETS_INSTANCE_COUNT) ==
                  bounds{1, 0});
            // The low 32 bits of the bytes these instances take are those of the three in the request.
            constexpr uint32_t wrapped = 3 + static_cast<uint32_t>(huge / 32);
            CHECK(refuses([](auto&, auto& desc) { desc.instance_count = wrapped; }, KHAOZ_ASSETS_INSTANCE_BYTES) ==
                  bounds{uint64_t{wrapped} * 96, 288});
            CHECK(refuses([](auto& request, auto&) { request.instances[2][23] = not_a_number; },
                          KHAOZ_ASSETS_INSTANCES) == bounds{0, bits(not_a_number)});
            CHECK(refuses([](auto&, auto& desc) { desc.patches = nullptr; }, KHAOZ_ASSETS_PATCHES) == bounds{1, 0});
            CHECK(refuses([](auto&, auto& desc) { desc.patch_count = 0; }, KHAOZ_ASSETS_PATCH_COUNT) == bounds{1, 0});
            CHECK(refuses([](auto&, auto& desc) { desc.patch_bytes -= 8; }, KHAOZ_ASSETS_PATCH_BYTES) ==
                  bounds{2 * sizeof(khaoz_assets_foliage_patch), 2 * sizeof(khaoz_assets_foliage_patch) - 8});
            CHECK(refuses([](auto& request, auto&) { request.patches[1].mesh_key = 0; }, KHAOZ_ASSETS_PATCH_MESH) ==
                  bounds{1, 0});
            CHECK(refuses([](auto& request, auto&) { request.patches[0].instance_count = 0; },
                          KHAOZ_ASSETS_PATCH_RANGE) == bounds{1, 0});
            CHECK(refuses([](auto& request, auto&) { request.patches[1].first_instance = UINT32_MAX; },
                          KHAOZ_ASSETS_PATCH_RANGE) == bounds{3, huge + 1});
            CHECK(refuses([](auto& request, auto&) { request.patches[0].bounds_max[2] = infinite; },
                          KHAOZ_ASSETS_PATCH_VALUE) == bounds{0, bits(infinite)});
            CHECK(refuses([](auto& request, auto&) { request.patches[0].root_max[1] = infinite; },
                          KHAOZ_ASSETS_PATCH_VALUE) == bounds{0, bits(infinite)});
            CHECK(refuses([](auto& request, auto&) { request.patches[1].wind_scale_height = infinite; },
                          KHAOZ_ASSETS_PATCH_VALUE) == bounds{0, bits(infinite)});
            CHECK(refuses([](auto& request, auto&) { request.patches[1].flags = 4; }, KHAOZ_ASSETS_PATCH_FLAGS) ==
                  bounds{3, 4});
            CHECK(lookup(batch_key).token == 0);

            const batch_request request;
            const auto desc = request.desc();
            ok(khaoz_assets_foliage_batch_create(scene.renderer, &desc, &first, nullptr));
            const auto found = lookup(batch_key);
            CHECK(found.token == first);
            CHECK(same_bytes(found.patches, std::span{request.patches}));
            CHECK(lookup(batch_key + 1).token == 0);
            CHECK(khaoz_assets_foliage_batch_create(scene.renderer, &desc, &second, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(second == 0);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DUPLICATE_KEY);
            CHECK(refusal.actual == batch_key);

            ok(khaoz_assets_foliage_batch_unpublish(scene.renderer, first, nullptr));
            CHECK(lookup(batch_key).token == 0);
            expect_buffer(state.gpu, store.batch(first).instances, std::as_bytes(std::span{request.instances}));

            ok(khaoz_assets_foliage_batch_create(scene.renderer, &desc, &second, nullptr));
            ok(khaoz_assets_release(scene.renderer, first, nullptr));
            expect_stale_release(scene, KHAOZ_ASSETS_FOLIAGE_BATCH, first);
            CHECK(store.batch(first).token == 0);
            CHECK(lookup(batch_key).token == second);
            ok(khaoz_assets_release(scene.renderer, second, nullptr));
            CHECK(lookup(batch_key).token == 0);
        }
        device.verify_and_close();
    }

    TEST_CASE("OnlyAPlainMeshWithoutTangentsDrawsOpaqueFoliage") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            register_rigid(scene.renderer, false, rigid_reflection());
            const std::array<uint8_t, 4> texel{255, 255, 255, 255};
            const khaoz_assets_texture_desc image{sizeof(image),
                                                  KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                                                  1,
                                                  1,
                                                  KHAOZ_GPU_FORMAT_RGBA8_UNORM,
                                                  KHAOZ_ASSETS_MIPS_NONE,
                                                  texel.data(),
                                                  sizeof(texel)};
            khaoz_render_resource_token texture{};
            ok(khaoz_assets_texture_create(scene.renderer, &image, &texture, nullptr));
            auto key = first_mesh_key;
            const auto opaque = [&](const khaoz_assets_material_desc& described, std::size_t set_float) {
                std::array<float, 48> streams{};
                streams.at(set_float) = -1.0F;
                khaoz_render_resource_token material{}, mesh{};
                ok(khaoz_assets_material_create(scene.renderer, &described, &material, nullptr));
                auto desc = mesh_request(material);
                desc.vertices = streams.data();
                desc.caller_key = ++key;
                ok(khaoz_assets_mesh_create(scene.renderer, &desc, &mesh, nullptr));
                return present(resolve(scene.renderer).assets.mesh(mesh)).opaque_foliage;
            };
            // The third vertex ends with its texture coordinates and its tangent.
            constexpr std::size_t last_coordinate = 43;
            constexpr std::size_t last_tangent = 47;
            const auto plain = material_request();
            CHECK(opaque(plain, last_coordinate));
            CHECK_FALSE(opaque(plain, last_tangent));
            CHECK_FALSE(opaque(plain, last_tangent - 3));
            CHECK_FALSE(opaque(material_request(0, 0.5F), last_coordinate));
            CHECK_FALSE(opaque(material_request(texture), last_coordinate));
            auto glowing = plain;
            glowing.emissive_factor[2] = 0.25F;
            CHECK_FALSE(opaque(glowing, last_coordinate));
            auto rough = plain;
            rough.roughness = texture;
            CHECK_FALSE(opaque(rough, last_coordinate));
        }
        device.verify_and_close();
    }
}
