#include "gpu_test_device.hpp"
#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>
#include <numeric>
#include <span>
#include <thread>

using khaoz::gpu::test::headless;
using khaoz::gpu::test::ok;

namespace {

struct renderer_fixture {
    headless device;
    khaoz_renderer_token id{};

    renderer_fixture() {
        const khaoz_render_renderer_desc desc{sizeof(desc), KHAOZ_RENDER_DESCRIPTOR_VERSION, device.id};
        ok(khaoz_render_renderer_create(&desc, &id, nullptr));
    }

    ~renderer_fixture() {
        if (id != 0)
            khaoz_render_renderer_destroy(id, nullptr);
    }
};

struct packet_fixture {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(packet_fixture), 2};
    std::array<khaoz_render_packet_block, 2> blocks{
        {{KHAOZ_RENDER_BLOCK_RIGID_INSTANCES, offsetof(packet_fixture, rigid), sizeof(khaoz_render_rigid_instance), 1,
          sizeof(khaoz_render_rigid_instance), 13},
         {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(packet_fixture, view), sizeof(khaoz_render_frame_view), 1,
          sizeof(khaoz_render_frame_view), 21}}};
    khaoz_render_frame_view view{};
    uint64_t gap{};
    khaoz_render_rigid_instance rigid{};
};

void check_packet_refusal(khaoz_renderer_token renderer, const void* packet, uint32_t size, uint32_t reason,
                          uint32_t index, uint32_t kind, uint64_t expected, uint64_t actual) {
    khaoz_render_prepare_results results{1, 1, 1};
    khaoz_render_refusal refusal{};
    CHECK(khaoz_render_prepare(renderer, packet, size, &results, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(refusal.reason == reason);
    CHECK(refusal.renderer == renderer);
    CHECK(refusal.block_index == index);
    CHECK(refusal.block_kind == kind);
    CHECK(refusal.expected == expected);
    CHECK(refusal.actual == actual);
    CHECK(results.packet_digest == 0);
}

uint64_t fold_bytes(uint64_t seed, std::span<const std::byte> bytes) {
    return std::accumulate(bytes.begin(), bytes.end(), seed, [](uint64_t hash, std::byte byte) {
        return (hash ^ std::to_integer<uint8_t>(byte)) * UINT64_C(1099511628211);
    });
}

} // namespace

TEST_SUITE("RenderPacket") {
    TEST_CASE("PrepareChecksPacketHeader") {
        renderer_fixture renderer;
        constexpr auto no_block = KHAOZ_RENDER_PACKET_NO_BLOCK;
        packet_fixture packet;
        check_packet_refusal(renderer.id, nullptr, sizeof(packet), KHAOZ_RENDER_REASON_PACKET_BUFFER, no_block, 0,
                             sizeof(packet.header), 0);
        check_packet_refusal(renderer.id, &packet, sizeof(packet.header) - 1, KHAOZ_RENDER_REASON_PACKET_BUFFER,
                             no_block, 0, sizeof(packet.header), sizeof(packet.header) - 1);

        const auto bytes = std::as_bytes(std::span{&packet, 1});
        check_packet_refusal(renderer.id, bytes.data() + 1, sizeof(packet) - 1, KHAOZ_RENDER_REASON_PACKET_ALIGNMENT,
                             no_block, 0, KHAOZ_RENDER_PACKET_ALIGNMENT, 1);

        packet.header.version = 2;
        check_packet_refusal(renderer.id, &packet, sizeof(packet), KHAOZ_RENDER_REASON_PACKET_VERSION, no_block, 0,
                             KHAOZ_RENDER_PACKET_VERSION, 2);
        packet.header.version = KHAOZ_RENDER_PACKET_VERSION;

        packet.header.header_size = sizeof(packet.header) - 1;
        check_packet_refusal(renderer.id, &packet, sizeof(packet), KHAOZ_RENDER_REASON_PACKET_HEADER_SIZE, no_block, 0,
                             sizeof(packet.header), packet.header.header_size);
        packet.header.header_size = sizeof(packet.header);

        packet.header.total_size = sizeof(packet) + 1;
        check_packet_refusal(renderer.id, &packet, sizeof(packet), KHAOZ_RENDER_REASON_PACKET_TOTAL_SIZE, no_block, 0,
                             sizeof(packet), packet.header.total_size);
        packet.header.total_size = sizeof(packet);

        packet.header.block_count = UINT32_MAX;
        check_packet_refusal(renderer.id, &packet, sizeof(packet), KHAOZ_RENDER_REASON_PACKET_TABLE_BOUNDS, no_block, 0,
                             sizeof(packet.header) + uint64_t{UINT32_MAX} * sizeof(packet.blocks[0]), sizeof(packet));
    }

    TEST_CASE("PrepareChecksBlockMetadata") {
        renderer_fixture renderer;
        constexpr auto rigid = KHAOZ_RENDER_BLOCK_RIGID_INSTANCES;
        constexpr auto view = KHAOZ_RENDER_BLOCK_FRAME_VIEW;
        packet_fixture packet;
        const auto original = packet.blocks;
        auto check = [&](uint32_t reason, uint32_t index, uint32_t kind, uint64_t expected, uint64_t actual) {
            check_packet_refusal(renderer.id, &packet, sizeof(packet), reason, index, kind, expected, actual);
            packet.blocks = original;
        };

        packet.blocks[0].kind = UINT32_MAX;
        check(KHAOZ_RENDER_REASON_BLOCK_KIND, 0, UINT32_MAX, 0, UINT32_MAX);
        packet.blocks[0].kind = KHAOZ_RENDER_BLOCK_POST_SETTINGS;
        check(KHAOZ_RENDER_REASON_BLOCK_KIND, 0, KHAOZ_RENDER_BLOCK_POST_SETTINGS, 0, KHAOZ_RENDER_BLOCK_POST_SETTINGS);

        --packet.blocks[0].offset;
        check(KHAOZ_RENDER_REASON_BLOCK_ALIGNMENT, 0, rigid, KHAOZ_RENDER_PACKET_ALIGNMENT, packet.blocks[0].offset);
        packet.blocks[0].offset = sizeof(packet.header);
        check(KHAOZ_RENDER_REASON_BLOCK_BOUNDS, 0, rigid, offsetof(packet_fixture, view), sizeof(packet.header));
        packet.blocks[0].offset = UINT32_MAX - 7;
        check(KHAOZ_RENDER_REASON_BLOCK_BOUNDS, 0, rigid, sizeof(packet),
              uint64_t{packet.blocks[0].offset} + packet.blocks[0].size);

        ++packet.blocks[0].stride;
        check(KHAOZ_RENDER_REASON_BLOCK_STRIDE, 0, rigid, sizeof(packet.rigid), packet.blocks[0].stride);
        --packet.blocks[0].size;
        check(KHAOZ_RENDER_REASON_BLOCK_SIZE, 0, rigid, sizeof(packet.rigid), packet.blocks[0].size);
        packet.blocks[0].count = UINT32_MAX;
        check(KHAOZ_RENDER_REASON_BLOCK_SIZE, 0, rigid, uint64_t{UINT32_MAX} * sizeof(packet.rigid),
              sizeof(packet.rigid));

        packet.blocks[1].count = 0;
        packet.blocks[1].size = 0;
        check(KHAOZ_RENDER_REASON_BLOCK_COUNT, 1, view, 1, 0);
        packet.blocks[1] = packet.blocks[0];
        packet.blocks[1].offset = offsetof(packet_fixture, view);
        check(KHAOZ_RENDER_REASON_BLOCK_DUPLICATE, 1, rigid, 0, 1);
        packet.blocks[0].offset = packet.blocks[1].offset + 8;
        check(KHAOZ_RENDER_REASON_BLOCK_OVERLAP, 1, view, 0, 1);

        packet.header.block_count = 1;
        check(KHAOZ_RENDER_REASON_BLOCK_MISSING, KHAOZ_RENDER_PACKET_NO_BLOCK, view, 1, 0);
    }

    TEST_CASE("PrepareHashesOnlyPayloadsInTableOrder") {
        renderer_fixture renderer;
        packet_fixture packet;
        packet.view.frame_index = 17;
        packet.view.internal_width = 800;
        packet.rigid.mesh_token = 0x123456789abcdefULL;
        packet.rigid.anchor_x = -16777217;
        packet.gap = UINT64_MAX;

        khaoz_render_prepare_results results{};
        khaoz_render_refusal refusal{};
        ok(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &results, &refusal));
        const auto rigid = std::as_bytes(std::span{&packet.rigid, 1});
        const auto view = std::as_bytes(std::span{&packet.view, 1});
        constexpr uint64_t fnv_basis = UINT64_C(14695981039346656037);
        CHECK(results.packet_digest == fold_bytes(fold_bytes(fnv_basis, rigid), view));
        CHECK(results.block_count == 2);
        CHECK(results.rigid_instance_count == 1);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_NONE);

        packet.blocks[0].offset = sizeof(packet);
        packet.blocks[0].count = 0;
        packet.blocks[0].size = 0;
        ok(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &results, &refusal));
        CHECK(results.packet_digest == fold_bytes(fnv_basis, view));
        CHECK(results.rigid_instance_count == 0);

        packet.blocks[0] = packet.blocks[1];
        packet.header.block_count = 1;
        ok(khaoz_render_prepare(renderer.id, &packet, sizeof(packet), &results, &refusal));
        CHECK(results.packet_digest == fold_bytes(fnv_basis, view));
        CHECK(results.block_count == 1);
        CHECK(results.rigid_instance_count == 0);
    }

    TEST_CASE("RecordReportsUnportedFeature") {
        renderer_fixture renderer;
        khaoz_render_record_results results{1, 1};
        khaoz_render_refusal refusal{};
        CHECK(khaoz_render_record(renderer.id, 0, 0, &results, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_FEATURE_UNPORTED);
        CHECK(refusal.feature == KHAOZ_RENDER_FEATURE_FRAME_RECORDING);
        CHECK(refusal.renderer == renderer.id);
        CHECK(refusal.device == renderer.device.id);
        CHECK(results.recorded_pass_count == 0);
        CHECK(results.recorded_draw_count == 0);
    }

    TEST_CASE("PrepareAndRecordRequireResults") {
        renderer_fixture renderer;
        khaoz_render_refusal refusal{};
        CHECK(khaoz_render_prepare(renderer.id, nullptr, 0, nullptr, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_OUTPUT_REQUIRED);
        CHECK(refusal.renderer == renderer.id);
        CHECK(khaoz_render_record(renderer.id, 0, 0, nullptr, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_OUTPUT_REQUIRED);
        CHECK(refusal.renderer == renderer.id);
    }

    TEST_CASE("PrepareAndRecordCheckRendererIdentityAndOwner") {
        renderer_fixture renderer;
        auto check = [](khaoz_renderer_token token, khaoz_status status, uint32_t reason, khaoz_gpu_handle device) {
            khaoz_render_prepare_results prepared{};
            khaoz_render_refusal refusal{};
            CHECK(khaoz_render_prepare(token, nullptr, 0, &prepared, &refusal) == status);
            CHECK(refusal.reason == reason);
            CHECK(refusal.renderer == token);
            CHECK(refusal.device == device);

            khaoz_render_record_results recorded{};
            CHECK(khaoz_render_record(token, 0, 0, &recorded, &refusal) == status);
            CHECK(refusal.reason == reason);
            CHECK(refusal.renderer == token);
            CHECK(refusal.device == device);
        };

        check(renderer.device.id, KHAOZ_ERROR_WRONG_KIND, KHAOZ_RENDER_REASON_RENDERER_KIND, 0);
        std::thread other(
            [&] { check(renderer.id, KHAOZ_ERROR_WRONG_OWNER, KHAOZ_RENDER_REASON_WRONG_THREAD, renderer.device.id); });
        other.join();

        ok(khaoz_render_renderer_destroy(renderer.id, nullptr));
        check(renderer.id, KHAOZ_ERROR_STALE_HANDLE, KHAOZ_RENDER_REASON_RENDERER_STALE, 0);
        renderer.id = 0;
    }
}
