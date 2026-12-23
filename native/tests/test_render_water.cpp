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
        settings.parts = KHAOZ_RENDER_WATER_PLANES;
        looks[0].swell_amplitude = 0.5F;
        looks[0].swell_wavelength = 6.0F;
        planes[1].look = 1;
        planes[1].focus_axes = KHAOZ_RENDER_WATER_NO_FOCUS;
    }

    prepared_frame prepare() const {
        frame_packet packet;
        khaoz_render_refusal error{};
        REQUIRE(read_frame_packet(this, sizeof(water_packet), packet, error));
        prepared_frame frame;
        packet.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
        return frame;
    }

    bool refused() const { return prepare().first_unported_feature() == KHAOZ_RENDER_FEATURE_WATER; }
};

} // namespace

TEST_SUITE("RenderWater") {
    TEST_CASE("APlaneNamesRowsThePacketCarries") {
        water_packet packet;
        frame_packet decoded;
        khaoz_render_refusal refusal{};
        REQUIRE(read_frame_packet(&packet, sizeof(packet), decoded, refusal));

        using bounds = std::array<uint64_t, 2>;
        const auto refuses = [&](khaoz_render_reason reason, uint32_t block) {
            refusal = {};
            CHECK_FALSE(read_frame_packet(&packet, sizeof(packet), decoded, refusal));
            CHECK(refusal.reason == reason);
            CHECK(refusal.block_index == block);
            CHECK(refusal.block_kind == packet.blocks.at(block).kind);
            packet = {};
            return bounds{refusal.expected, refusal.actual};
        };
        packet.planes[1].look = 2;
        CHECK(refuses(KHAOZ_RENDER_REASON_WATER_ROW, 3) == bounds{2, 2});
        packet.planes[2].focus_axes = 1;
        CHECK(refuses(KHAOZ_RENDER_REASON_WATER_ROW, 3) == bounds{1, 1});
        packet.header.block_count = 4;
        CHECK(refuses(KHAOZ_RENDER_REASON_WATER_ROW, 3) == bounds{0, 0});
        packet.planes[2].clipmap_levels = KHAOZ_RENDER_WATER_CLIPMAP_MAX_LEVELS + 1;
        CHECK(refuses(KHAOZ_RENDER_REASON_WATER_LEVEL_COUNT, 3) ==
              bounds{KHAOZ_RENDER_WATER_CLIPMAP_MAX_LEVELS, KHAOZ_RENDER_WATER_CLIPMAP_MAX_LEVELS + 1});
        packet.settings.disc_count = KHAOZ_RENDER_MAX_SKY_DISCS + 1;
        CHECK(refuses(KHAOZ_RENDER_REASON_WATER_DISC_COUNT, 1) ==
              bounds{KHAOZ_RENDER_MAX_SKY_DISCS, KHAOZ_RENDER_MAX_SKY_DISCS + 1});
    }

    TEST_CASE("OnlyProceduralPlanesAreAdmitted") {
        water_packet packet;
        CHECK(packet.prepare().first_unported_feature() == 0);

        for (uint32_t part = KHAOZ_RENDER_WATER_CLIPMAP; part <= KHAOZ_RENDER_WATER_BOUNDED * 2U; part <<= 1U) {
            CAPTURE(part);
            packet.settings.parts = KHAOZ_RENDER_WATER_PLANES | part;
            CHECK(packet.refused());
        }
        packet.settings.parts = 0;
        CHECK(packet.refused());

        packet = {};
        packet.looks[1].wave_source = KHAOZ_RENDER_WATER_FFT_OCEAN;
        CHECK(packet.refused());
        packet = {};
        packet.planes[2].focus_axes = KHAOZ_RENDER_WATER_NO_FOCUS;
        CHECK(packet.refused());
        packet = {};
        packet.header.block_count = 2;
        packet.settings.parts = KHAOZ_RENDER_WATER_BOUNDED;
        CHECK(packet.refused());
    }

    TEST_CASE("AnUnseenPlaneKeepsItsSlotAndTakesNoGeometry") {
        water_packet packet;
        for (std::size_t lane = 0; lane < 16; lane += 5)
            packet.view.view_projection[lane] = 1.0F;
        packet.view.render_origin[1] = 2.0F;
        packet.looks[0].opacity = 0.25F;
        packet.looks[1].opacity = 0.75F;
        packet.planes[0].center[2] = 9.0F;
        packet.planes[1].center[1] = 2.25F;
        packet.planes[2].center[1] = 2.5F;
        // Past the far edge by less than the swell can carry a crest.
        packet.planes[2].center[2] = 1.25F;
        packet.looks[0].swell_steepness = 0.6F;
        frame_packet decoded;
        khaoz_render_refusal refusal{};
        REQUIRE(read_frame_packet(&packet, sizeof(packet), decoded, refusal));
        // The raster matrix carries the jitter, so it must not decide which planes are seen.
        std::array<float, 16> raster{};
        raster[12] = 100.0F;
        constexpr std::array light{1.0F, 1.0F, 1.0F, 1.0F};
        water_images water;
        water.pack(decoded, {.raster = raster, .light_color = light, .atmosphere = false});

        REQUIRE(water.draws.size() == 2);
        CHECK(water.draws[0] == water_draw{1, water_route::quad, 0});
        CHECK(water.draws[1] == water_draw{2, water_route::grid, 0});
        CHECK(water.quads.size() == water_quad_vertices);
        CHECK(water.grids.size() == water_grid_vertices);
        REQUIRE(water.slots.size() == 3);
        CHECK(water.slots[0].uniform.shore_glint[3] == 0.0F);
        CHECK(water.slots[1].uniform.view_projection == raster);
        CHECK(water.slots[1].uniform.shore_glint[3] == 0.75F);
        CHECK(water.slots[1].uniform.surf_shape[2] == 0.25F);
        CHECK(water.slots[2].uniform.shore_glint[3] == 0.25F);
        CHECK(water.slots[2].uniform.surf_shape[2] == 0.5F);
    }
}

} // namespace khaoz::render
