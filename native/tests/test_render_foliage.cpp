#include "render/foliage_anchor.hpp"
#include "render/foliage_images.hpp"
#include "render/frame_packet.hpp"
#include "render_assets_fixture.hpp"

#if defined(__unix__) || defined(__APPLE__)
#include "gpu_wait_control.hpp"
#endif

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>
#include <vector>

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
                sizeof(patches),
                0,
                0,
                {}};
    }
};

// A batch without a buffer, for what the packet reads of it.
template <bool Anchored = false> foliage_batch_lookup one_batch(const batch_request& request) {
    return {&request, [](const void* context, uint64_t key) noexcept {
                static foliage_anchor somewhere;
                foliage_batch_view batch;
                if (key != batch_key)
                    return batch;
                batch.token = 7;
                batch.patches = static_cast<const batch_request*>(context)->patches;
                batch.anchor = Anchored ? &somewhere : nullptr;
                return batch;
            }};
}

struct foliage_packet {
    static constexpr std::size_t rows = 4;

    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(foliage_packet), 4};
    std::array<khaoz_render_packet_block, 4> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(foliage_packet, view), sizeof(view), 1, sizeof(view), 0},
        {KHAOZ_RENDER_BLOCK_FOLIAGE_UNIFORMS, offsetof(foliage_packet, uniforms), sizeof(uniforms), 2,
         sizeof(khaoz_render_foliage_uniforms), 0},
        {KHAOZ_RENDER_BLOCK_FOLIAGE_DRAWS, offsetof(foliage_packet, draws), sizeof(draws), rows,
         sizeof(khaoz_render_foliage_draw), 0},
        {KHAOZ_RENDER_BLOCK_FOLIAGE_CASTERS, offsetof(foliage_packet, casters), sizeof(casters), 1,
         sizeof(khaoz_render_foliage_draw), 0},
    }};
    khaoz_render_frame_view view{};
    std::array<khaoz_render_foliage_uniforms, 2> uniforms{};
    std::array<khaoz_render_foliage_draw, rows> draws{};
    khaoz_render_foliage_draw casters{};

    foliage_packet() {
        view.display_width = view.internal_width = 32;
        view.display_height = view.internal_height = 24;
        // The clip volume of an identity matrix: x and y from -1 to 1 and z from 0 to 1.
        for (std::size_t lane = 0; lane < 4; ++lane)
            view.absolute_view_projection[lane * 5] = 1.0F;
        for (auto& row : draws)
            row = whole_patch(0);
        casters = whole_patch(1);
    }

    // The patches of a batch_request hold one plant and two, and only the second casts.
    static khaoz_render_foliage_draw whole_patch(uint32_t patch) {
        khaoz_render_foliage_draw row{};
        row.batch_key = batch_key;
        row.patch = patch;
        row.instance_count = patch + 1;
        return row;
    }
};

struct refused_row {
    uint32_t reason;
    uint32_t block;
    uint32_t row;
    std::array<uint64_t, 2> bounds;

    bool operator==(const refused_row&) const = default;
};

refused_row read(const foliage_packet& packet, foliage_batch_lookup batches, frame_packet& frame) {
    khaoz_render_refusal refusal{};
    const bool valid = read_frame_packet(&packet, sizeof(packet), frame, refusal, {}, batches);
    CHECK(valid == (refusal.reason == 0));
    return {refusal.reason, refusal.block_kind, refusal.descriptor_value, {refusal.expected, refusal.actual}};
}

} // namespace

TEST_SUITE("RenderFoliage") {
    TEST_CASE("APatchRowStaysInsideThePacketAndItsLiveBatch") {
        const batch_request batch;
        const auto batches = one_batch(batch);
        const auto refusal = [&](auto edit) {
            foliage_packet packet;
            edit(packet);
            frame_packet frame;
            return read(packet, batches, frame);
        };
        constexpr auto draws = static_cast<uint32_t>(KHAOZ_RENDER_BLOCK_FOLIAGE_DRAWS);
        constexpr auto casters = static_cast<uint32_t>(KHAOZ_RENDER_BLOCK_FOLIAGE_CASTERS);
        constexpr uint32_t most = std::numeric_limits<uint32_t>::max();

        CHECK(refusal([](auto&) {}) == refused_row{});
        CHECK(refusal([](auto& packet) { packet.draws[3] = foliage_packet::whole_patch(1); }) == refused_row{});
        CHECK(refusal([](auto& packet) { packet.draws[2].uniform_slot = 2; }) ==
              refused_row{KHAOZ_RENDER_REASON_FOLIAGE_SLOT, draws, 2, {2, 2}});
        CHECK(refusal([](auto& packet) { packet.casters.uniform_slot = most; }) ==
              refused_row{KHAOZ_RENDER_REASON_FOLIAGE_SLOT, casters, 0, {2, most}});
        CHECK(refusal([](auto& packet) { packet.draws[1].patch = 2; }) ==
              refused_row{KHAOZ_RENDER_REASON_FOLIAGE_PATCH, draws, 1, {2, 2}});
        CHECK(refusal([](auto& packet) {
                  packet.draws[3] = foliage_packet::whole_patch(1);
                  packet.draws[3].instance_count = 3;
              }) == refused_row{KHAOZ_RENDER_REASON_FOLIAGE_COUNT, draws, 3, {2, 3}});
        CHECK(refusal([](auto& packet) { packet.draws[0].instance_count = most; }) ==
              refused_row{KHAOZ_RENDER_REASON_FOLIAGE_COUNT, draws, 0, {1, most}});
        CHECK(refusal([](auto& packet) { packet.casters.instance_count = 0; }) ==
              refused_row{KHAOZ_RENDER_REASON_FOLIAGE_COUNT, casters, 0, {1, 0}});
        CHECK(refusal([](auto& packet) { packet.casters = foliage_packet::whole_patch(0); }) ==
              refused_row{KHAOZ_RENDER_REASON_FOLIAGE_CASTER, casters, 0, {KHAOZ_ASSETS_FOLIAGE_CASTS_SHADOWS, 0}});
        // A row and its batch agree on where the plants stand.
        constexpr uint64_t anchored = KHAOZ_RENDER_FOLIAGE_ANCHORED;
        const auto stand = [](foliage_packet& packet) {
            packet.casters.flags |= KHAOZ_RENDER_FOLIAGE_ANCHORED;
            for (auto& row : packet.draws)
                row.flags |= KHAOZ_RENDER_FOLIAGE_ANCHORED;
        };
        CHECK(refusal([](auto& packet) { packet.draws[2].flags = KHAOZ_RENDER_FOLIAGE_ANCHORED; }) ==
              refused_row{KHAOZ_RENDER_REASON_FOLIAGE_ANCHOR, draws, 2, {0, anchored}});
        {
            foliage_packet packet;
            stand(packet);
            packet.casters.flags = KHAOZ_RENDER_FOLIAGE_UNCULLED;
            frame_packet frame;
            CHECK(read(packet, one_batch<true>(batch), frame) ==
                  refused_row{KHAOZ_RENDER_REASON_FOLIAGE_ANCHOR, casters, 0, {anchored, 0}});
            stand(packet);
            CHECK(read(packet, one_batch<true>(batch), frame) == refused_row{});
        }
        // Nobody knows the patches of a batch that is gone, and nothing draws them.
        CHECK(refusal([](auto& packet) {
                  packet.draws[1].batch_key = batch_key + 1;
                  packet.draws[1].patch = most;
              }) == refused_row{});

        // A buffer counts its bytes in 32 bits, so it holds no more slots than that.
        CHECK(refusal([](auto& packet) {
                  auto& block = packet.blocks[1];
                  block.count = static_cast<uint32_t>(huge / sizeof(foliage_slot));
                  block.size = block.count * block.stride;
              }) == refused_row{KHAOZ_RENDER_REASON_BLOCK_COUNT,
                                KHAOZ_RENDER_BLOCK_FOLIAGE_UNIFORMS,
                                0,
                                {huge / sizeof(foliage_slot) - 1, huge / sizeof(foliage_slot)}});
    }

    TEST_CASE("TheCameraKeepsTheLivePatchesItCanSee") {
        const batch_request batch;
        foliage_packet packet;
        packet.uniforms[1].focus_radius[3] = 60.0F;
        // Far behind the camera, from where its shadow can still fall into the picture.
        packet.casters.bounds_min[2] = packet.casters.bounds_max[2] = -500.0F;
        const auto kept = [&](auto edit) {
            auto changed = packet;
            // Beyond the near plane, where a cascade would still keep it.
            changed.draws[0].bounds_min[2] = changed.draws[0].bounds_max[2] = -0.5F;
            changed.draws[1].bounds_min[0] = 1.0F;
            changed.draws[1].bounds_max[0] = 2.0F;
            changed.draws[1].cull_radius = 0.25F;
            changed.draws[2].bounds_max[0] = 3.0F;
            changed.draws[2].cull_radius = 0.75F;
            changed.draws[3] = foliage_packet::whole_patch(1);
            changed.draws[3].uniform_slot = 1;
            edit(changed);
            frame_packet frame;
            REQUIRE(read(changed, one_batch(batch), frame) == refused_row{});
            frame.foliage_batches = one_batch(batch);
            prepared_frame prepared;
            frame.pack(prepared, KHAOZ_GPU_BACKEND_VULKAN);
            std::vector<uint32_t> rows;
            std::span<const std::byte> image;
            REQUIRE(prepared.images.image(KHAOZ_RENDER_IMAGE_FOLIAGE_DRAWS, image));
            CHECK(same_bytes(std::span{prepared.images.foliage.casters}, std::span{&changed.casters, 1}));
            for (const auto& draw : prepared.images.foliage.draws)
                for (uint32_t row = 0; row < foliage_packet::rows; ++row)
                    if (same_bytes(std::span{&draw, 1}, std::span{changed.draws}.subspan(row, 1)))
                        rows.push_back(row);
            CHECK(image.size() == rows.size() * sizeof(khaoz_render_foliage_draw));
            REQUIRE(prepared.images.image(KHAOZ_RENDER_IMAGE_FOLIAGE_SLOTS, image));
            CHECK(image.size() == 2 * sizeof(foliage_slot));
            CHECK(prepared.images.foliage.slots[1].uniforms.focus_radius[3] == 60.0F);
            return rows;
        };
        using rows = std::vector<uint32_t>;
        CHECK(kept([](auto&) {}) == rows{2, 3});
        CHECK(kept([](auto& changed) { changed.draws[0].flags = KHAOZ_RENDER_FOLIAGE_UNCULLED; }) == rows{0, 2, 3});
        CHECK(kept([](auto& changed) { changed.draws[2].batch_key = batch_key + 1; }) == rows{3});
        CHECK(kept([](auto& changed) {
                  changed.draws[0].bounds_max[2] = not_a_number;
                  changed.draws[1].cull_radius = infinite;
              }) == rows{0, 1, 2, 3});
    }

    TEST_CASE("NativeDrawsFoliageWithAndWithoutAnAnchor") {
        const batch_request batch;
        const auto unported = [&](foliage_batch_lookup batches, uint32_t flags) {
            foliage_packet packet;
            packet.casters.flags = flags;
            for (auto& row : packet.draws)
                row.flags = flags;
            frame_packet frame;
            REQUIRE(read(packet, batches, frame) == refused_row{});
            frame.post.flags = KHAOZ_RENDER_POST_HDR;
            frame.foliage_batches = batches;
            prepared_frame prepared;
            frame.pack(prepared, KHAOZ_GPU_BACKEND_VULKAN);
            CHECK(prepared.images.foliage.queued);
            return prepared.first_unported_feature();
        };
        CHECK(unported(one_batch(batch), 0) == 0);
        CHECK(unported(one_batch<true>(batch), KHAOZ_RENDER_FOLIAGE_ANCHORED) == 0);
    }
}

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
            CHECK(refuses(
                      [](auto& request, auto&) {
                          request.patches[0].instance_count = 2;
                          request.patches[0].flags = KHAOZ_ASSETS_FOLIAGE_CASTS_SHADOWS;
                      },
                      KHAOZ_ASSETS_PATCH_RANGE) == bounds{2, 1});
            CHECK(refuses([](auto& request, auto&) { request.patches[0].bounds_max[2] = infinite; },
                          KHAOZ_ASSETS_PATCH_VALUE) == bounds{0, bits(infinite)});
            CHECK(refuses([](auto& request, auto&) { request.patches[0].root_max[1] = infinite; },
                          KHAOZ_ASSETS_PATCH_VALUE) == bounds{0, bits(infinite)});
            CHECK(refuses([](auto& request, auto&) { request.patches[1].wind_scale_height = infinite; },
                          KHAOZ_ASSETS_PATCH_VALUE) == bounds{0, bits(infinite)});
            CHECK(refuses([](auto& request, auto&) { request.patches[1].flags = 4; }, KHAOZ_ASSETS_PATCH_FLAGS) ==
                  bounds{3, 4});
            CHECK(refuses([](auto&, auto& desc) { desc.flags = 2; }, KHAOZ_ASSETS_FLAGS) == bounds{1, 2});
            CHECK(refuses([](auto&, auto& desc) { desc.reserved = 7; }, KHAOZ_ASSETS_RESERVED) == bounds{0, 7});
            CHECK(refuses([](auto&, auto& desc) { desc.anchor[2] = 9; }, KHAOZ_ASSETS_ANCHOR) == bounds{0, 9});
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
                                                  1,
                                                  texel.data(),
                                                  sizeof(texel),
                                                  1};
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

#if defined(__unix__) || defined(__APPLE__)
TEST_SUITE("RenderDeviceLimits") {
    TEST_CASE("AMistakeInABatchIsNamedBeforeTheDeviceCanRefuse") {
        const khaoz::gpu::test::wait_control control;
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            batch_request request;
            khaoz_render_resource_token batch{};
            const auto refuses = [&](const khaoz_assets_foliage_batch_desc& desc) {
                khaoz_render_refusal refusal{};
                CHECK(khaoz_assets_foliage_batch_create(scene.renderer, &desc, &batch, &refusal) != KHAOZ_OK);
                return refusal;
            };
            const auto standing = request.desc();
            ok(khaoz_assets_foliage_batch_create(scene.renderer, &standing, &batch, nullptr));

            for (const uint32_t flags : {0U, uint32_t{KHAOZ_ASSETS_FOLIAGE_ANCHORED}}) {
                control.invoke(gpu_fixture_command::fail_next_buffer_creation);
                auto desc = request.desc();
                desc.flags = flags;
                CHECK(refuses(desc).reason == KHAOZ_ASSETS_REASON_DUPLICATE_KEY);
                desc.caller_key = 0;
                CHECK(refuses(desc).block_index == KHAOZ_ASSETS_CALLER_KEY);
                desc.caller_key = batch_key + 1;
                request.instances[2][23] = infinite;
                CHECK(refuses(desc).block_index == KHAOZ_ASSETS_INSTANCES);
                request.instances[2][23] = 1;
                CHECK(refuses(desc).reason == KHAOZ_ASSETS_REASON_GPU_FAILURE);
            }
        }
        device.verify_and_close();
    }
}
#endif
