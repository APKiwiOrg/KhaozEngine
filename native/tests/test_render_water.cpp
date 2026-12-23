#include "render/frame_packet.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>

namespace khaoz::render {
namespace {

struct water_packet {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(water_packet), 5};
    std::array<khaoz_render_packet_block, 5> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(water_packet, view), sizeof(view), 1, sizeof(view), 0},
        {KHAOZ_RENDER_BLOCK_WATER_SETTINGS, offsetof(water_packet, settings), sizeof(settings), 1, sizeof(settings), 0},
        {KHAOZ_RENDER_BLOCK_WATER_LOOKS, offsetof(water_packet, looks), sizeof(looks), 2,
         sizeof(khaoz_render_water_look), 0},
        {KHAOZ_RENDER_BLOCK_WATER_PLANES, offsetof(water_packet, planes), sizeof(planes), 3,
         sizeof(khaoz_render_water_plane), 0},
        {KHAOZ_RENDER_BLOCK_WATER_FOCUS_AXES, offsetof(water_packet, axes), sizeof(axes), 1, sizeof(axes), 0},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_water_settings settings{};
    std::array<khaoz_render_water_look, 2> looks{};
    std::array<khaoz_render_water_plane, 3> planes{};
    khaoz_render_water_focus_axes axes{};

    water_packet() {
        for (auto& plane : planes)
            plane.focus_axes = KHAOZ_RENDER_WATER_NO_FOCUS;
        planes[1].look = 1;
        planes[2].focus_axes = 0;
    }
};

} // namespace

TEST_SUITE("RenderWater") {
    TEST_CASE("APlaneNamesRowsThePacketCarries") {
        water_packet packet;
        frame_packet decoded;
        khaoz_render_refusal refusal{};
        REQUIRE(read_frame_packet(&packet, sizeof(packet), decoded, refusal));

        const auto refuses = [&](khaoz_render_reason reason, uint32_t block, uint64_t expected, uint64_t actual) {
            refusal = {};
            CHECK_FALSE(read_frame_packet(&packet, sizeof(packet), decoded, refusal));
            CHECK(refusal.reason == reason);
            CHECK(refusal.block_index == block);
            CHECK(refusal.block_kind == packet.blocks.at(block).kind);
            CHECK(refusal.expected == expected);
            CHECK(refusal.actual == actual);
            packet = {};
        };
        packet.planes[1].look = 2;
        refuses(KHAOZ_RENDER_REASON_WATER_ROW, 3, 2, 2);
        packet.planes[2].focus_axes = 1;
        refuses(KHAOZ_RENDER_REASON_WATER_ROW, 3, 1, 1);
        packet.header.block_count = 4;
        refuses(KHAOZ_RENDER_REASON_WATER_ROW, 3, 0, 0);
        packet.settings.disc_count = KHAOZ_RENDER_MAX_SKY_DISCS + 1;
        refuses(KHAOZ_RENDER_REASON_WATER_DISC_COUNT, 1, KHAOZ_RENDER_MAX_SKY_DISCS, KHAOZ_RENDER_MAX_SKY_DISCS + 1);
    }
}

} // namespace khaoz::render
