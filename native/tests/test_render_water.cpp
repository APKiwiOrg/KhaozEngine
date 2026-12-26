#include "render/buffer_limits.hpp"
#include "render/frame_packet.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <utility>
#include <vector>

namespace khaoz::render {
namespace {

template <uint32_t Planes> struct sized_water_packet {
    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(sized_water_packet), 5};
    // The header counts the first five. A test that needs a field raises the count.
    std::array<khaoz_render_packet_block, 8> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(sized_water_packet, view), sizeof(view), 1, sizeof(view), 0},
        {KHAOZ_RENDER_BLOCK_WATER_SETTINGS, offsetof(sized_water_packet, settings), sizeof(settings), 1,
         sizeof(settings), 0},
        {KHAOZ_RENDER_BLOCK_WATER_LOOKS, offsetof(sized_water_packet, looks), sizeof(looks), 2,
         sizeof(khaoz_render_water_look), 0},
        {KHAOZ_RENDER_BLOCK_WATER_PLANES, offsetof(sized_water_packet, planes), sizeof(planes), Planes,
         sizeof(khaoz_render_water_plane), 0},
        {KHAOZ_RENDER_BLOCK_WATER_FOCUS_AXES, offsetof(sized_water_packet, axes), sizeof(axes), 1, sizeof(axes), 0},
        {KHAOZ_RENDER_BLOCK_WATER_BATHYMETRY, offsetof(sized_water_packet, bathymetry), sizeof(bathymetry), 1,
         sizeof(bathymetry), 0},
        {KHAOZ_RENDER_BLOCK_WATER_OPTICS, offsetof(sized_water_packet, optics), sizeof(optics), 2,
         sizeof(khaoz_render_water_optics), 0},
        {KHAOZ_RENDER_BLOCK_WATER_SURFACES, offsetof(sized_water_packet, surfaces), sizeof(surfaces), 2,
         sizeof(khaoz_render_water_surface), 0},
    }};
    khaoz_render_frame_view view{};
    khaoz_render_water_settings settings{};
    std::array<khaoz_render_water_look, 2> looks{};
    std::array<khaoz_render_water_plane, Planes> planes{};
    khaoz_render_water_focus_axes axes{};
    khaoz_render_water_bathymetry bathymetry{};
    std::array<khaoz_render_water_optics, 2> optics{};
    std::array<khaoz_render_water_surface, 2> surfaces{};

    sized_water_packet() {
        settings.parts = KHAOZ_RENDER_WATER_PLANES;
        looks[0].swell_amplitude = 0.5F;
        looks[0].swell_wavelength = 6.0F;
        for (auto& plane : planes)
            plane.optics = KHAOZ_RENDER_WATER_NO_OPTICS;
        planes[1].look = 1;
        planes[1].focus_axes = KHAOZ_RENDER_WATER_NO_FOCUS;
    }

    prepared_frame prepare() const {
        frame_packet packet;
        khaoz_render_refusal error{};
        REQUIRE(read_frame_packet(this, sizeof(sized_water_packet), packet, error));
        prepared_frame frame;
        packet.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
        return frame;
    }

    bool refused() const { return prepare().first_unported_feature() == KHAOZ_RENDER_FEATURE_WATER; }
};

using water_packet = sized_water_packet<3>;

} // namespace

TEST_SUITE("RenderWater") {
    TEST_CASE("ABodyNamesRowsThePacketCarries") {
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
        packet.planes[0].optics = 0;
        CHECK(refuses(KHAOZ_RENDER_REASON_WATER_ROW, 3) == bounds{0, 0});
        packet.header.block_count = 7;
        packet.planes[0].optics = 2;
        CHECK(refuses(KHAOZ_RENDER_REASON_WATER_ROW, 3) == bounds{2, 2});
        packet.header.block_count = 8;
        packet.surfaces[1].look = 2;
        CHECK(refuses(KHAOZ_RENDER_REASON_WATER_ROW, 7) == bounds{2, 2});
        packet.planes[2].clipmap_levels = KHAOZ_RENDER_WATER_CLIPMAP_MAX_LEVELS + 1;
        CHECK(refuses(KHAOZ_RENDER_REASON_WATER_LEVEL_COUNT, 3) ==
              bounds{KHAOZ_RENDER_WATER_CLIPMAP_MAX_LEVELS, KHAOZ_RENDER_WATER_CLIPMAP_MAX_LEVELS + 1});
        packet.settings.disc_count = KHAOZ_RENDER_MAX_SKY_DISCS + 1;
        CHECK(refuses(KHAOZ_RENDER_REASON_WATER_DISC_COUNT, 1) ==
              bounds{KHAOZ_RENDER_MAX_SKY_DISCS, KHAOZ_RENDER_MAX_SKY_DISCS + 1});
    }

    TEST_CASE("TheLargestGridOfEveryPlaneFitsOneBuffer") {
        // The largest grid takes 18,493,720 bytes, and a 32-bit size names 232 of them.
        constexpr uint32_t most = 232;
        const auto reads = [](auto& packet, khaoz_render_refusal& refusal) {
            packet.settings.clipmap_ring_cells = 1000;
            packet.planes[0].clipmap_levels = KHAOZ_RENDER_WATER_CLIPMAP_MAX_LEVELS;
            frame_packet decoded;
            return read_frame_packet(&packet, sizeof(packet), decoded, refusal);
        };
        khaoz_render_refusal refusal{};
        sized_water_packet<most> full;
        CHECK(reads(full, refusal));
        sized_water_packet<most + 1> crowded;
        CHECK_FALSE(reads(crowded, refusal));
        CHECK(refusal.reason == KHAOZ_RENDER_REASON_BLOCK_COUNT);
        CHECK(refusal.block_kind == KHAOZ_RENDER_BLOCK_WATER_PLANES);
        CHECK(refusal.expected == most);
        CHECK(refusal.actual == most + 1);
    }

    TEST_CASE("PlanesAndSurfacesShareTheSlotsOf32Bits") {
        // A 32-bit size names 3,355,443 slots of 1280 bytes, whichever kind of body takes them.
        CHECK(items_left(sizeof(water_slot), 0) == 3'355'443);
        CHECK(items_left(sizeof(water_slot), 3'355'442) == 1);
        CHECK(items_left(sizeof(water_slot), 3'355'443) == 0);
        CHECK(items_left(sizeof(water_slot), UINT64_C(1) << 40U) == 0);
    }

    TEST_CASE("NoCopyAndNoCounterReportsASizeItCannotName") {
        CHECK(reported_size(UINT32_MAX) == UINT32_MAX);
        CHECK_FALSE(reported_size(uint64_t{UINT32_MAX} + 1).has_value());

        const std::array source{std::byte{1}, std::byte{2}};
        std::array<std::byte, 3> output{};
        uint32_t size = 7;
        CHECK(copy_payload(source, nullptr, 0, size));
        CHECK(size == 2);
        CHECK_FALSE(copy_payload(source, nullptr, 2, size));
        CHECK_FALSE(copy_payload(source, output.data(), 1, size));
        CHECK(output[0] == std::byte{});
        CHECK(copy_payload(source, output.data(), 3, size));
        CHECK(output == std::array{std::byte{1}, std::byte{2}, std::byte{}});
        CHECK(copy_payload({}, output.data(), 0, size));
        CHECK(size == 0);

        uint32_t counter = UINT32_MAX - 2;
        add_bytes(counter, 1);
        CHECK(counter == UINT32_MAX - 1);
        add_bytes(counter, UINT64_C(1) << 40U);
        CHECK(counter == UINT32_MAX);
    }

    TEST_CASE("OnlyBodiesTheRendererDrawsAreAdmitted") {
        water_packet packet;
        CHECK(packet.prepare().first_unported_feature() == 0);
        packet.settings.parts = KHAOZ_RENDER_WATER_PLANES | KHAOZ_RENDER_WATER_CLIPMAP;
        packet.planes[2].focus_axes = KHAOZ_RENDER_WATER_NO_FOCUS;
        packet.planes[2].clipmap_levels = 2;
        CHECK(packet.prepare().first_unported_feature() == 0);
        // A plane that names both grids says nothing about which one draws it.
        packet.planes[2].focus_axes = 0;
        CHECK(packet.refused());
        packet.settings.parts = KHAOZ_RENDER_WATER_CLIPMAP;
        packet.planes[2].clipmap_levels = 0;
        CHECK(packet.refused());

        for (uint32_t part = KHAOZ_RENDER_WATER_OCEAN; part <= KHAOZ_RENDER_WATER_BOUNDED * 2U; part <<= 1U) {
            CAPTURE(part);
            packet.settings.parts = KHAOZ_RENDER_WATER_PLANES | part;
            CHECK(packet.refused() == (part > KHAOZ_RENDER_WATER_BOUNDED));
        }
        packet.settings.parts = 0;
        CHECK(packet.refused());

        // An ocean needs the part that brings its sea, and a grid whatever its swell.
        packet = {};
        packet.looks[0].swell_amplitude = 0.0F;
        packet.looks[0].wave_source = KHAOZ_RENDER_WATER_FFT_OCEAN;
        CHECK(packet.refused());
        packet.settings.parts |= KHAOZ_RENDER_WATER_OCEAN;
        CHECK_FALSE(packet.refused());
        packet.planes[0].focus_axes = KHAOZ_RENDER_WATER_NO_FOCUS;
        CHECK(packet.refused());
        packet = {};
        packet.settings.parts |= KHAOZ_RENDER_WATER_OCEAN;
        packet.looks[1].wave_source = KHAOZ_RENDER_WATER_FFT_OCEAN + 1;
        CHECK(packet.refused());
        packet = {};
        packet.planes[2].focus_axes = KHAOZ_RENDER_WATER_NO_FOCUS;
        CHECK(packet.refused());

        // A bounded surface needs its part, with planes and without them, and an ocean on it the part of its sea.
        packet = {};
        packet.header.block_count = 8;
        CHECK(packet.refused());
        packet.settings.parts |= KHAOZ_RENDER_WATER_BOUNDED;
        CHECK_FALSE(packet.refused());
        packet.settings.parts = KHAOZ_RENDER_WATER_BOUNDED;
        CHECK(packet.refused());
        std::swap(packet.blocks[3], packet.blocks[7]);
        packet.header.block_count = 4;
        CHECK_FALSE(packet.refused());
        packet.looks[0].wave_source = KHAOZ_RENDER_WATER_FFT_OCEAN;
        CHECK(packet.refused());
        packet.settings.parts |= KHAOZ_RENDER_WATER_OCEAN;
        CHECK_FALSE(packet.refused());
        packet.header.block_count = 3;
        CHECK(packet.refused());
    }

    TEST_CASE("ASurfaceTakesTheSlotAfterEveryPlaneAndIsNeverCulled") {
        water_packet packet;
        packet.header.block_count = 8;
        packet.settings.parts |= uint32_t{KHAOZ_RENDER_WATER_BOUNDED} | KHAOZ_RENDER_WATER_OCEAN;
        for (std::size_t lane = 0; lane < 16; lane += 5)
            packet.view.view_projection[lane] = 1.0F;
        packet.view.render_origin[1] = 2.0F;
        // Behind the last edge of the view, like both surfaces.
        for (auto& plane : packet.planes)
            plane.center[2] = 90.0F;
        packet.looks[0].opacity = 0.25F;
        packet.looks[1].opacity = 0.75F;
        packet.looks[1].wave_source = KHAOZ_RENDER_WATER_FFT_OCEAN;
        packet.looks[1].column_extinction[3] = 1.0F;
        packet.planes[1].look = 0;
        packet.planes[1].focus_axes = 0;
        for (std::size_t i = 0; i < 2; ++i) {
            auto& surface = packet.surfaces[i];
            surface.mesh_key = 40 + i;
            surface.look = i == 0 ? 1U : 0U;
            surface.surface_y = 0.5F + static_cast<float>(i);
            for (std::size_t lane = 0; lane < 16; ++lane) {
                surface.local_to_render[lane] = static_cast<float>(100 * i + lane) + 90.0F;
                surface.render_to_local[lane] = -surface.local_to_render[lane];
            }
        }
        const auto frame = packet.prepare();
        const auto& water = frame.images.water;
        CHECK(water.draws.empty());
        CHECK_FALSE(water.draws_nothing());
        CHECK(water.plane_count() == 3);
        CHECK(water.ocean.wanted);
        CHECK(water.column_planes == 1);
        REQUIRE(water.slots.size() == 5);
        CHECK(water.slots[2].uniform.shore_glint[3] == 0.0F);
        CHECK(water.slots[3].uniform.shore_glint[3] == 0.75F);
        CHECK(water.slots[3].uniform.surf_shape[2] == 0.5F);
        CHECK(water.slots[3].uniform.fft_params[0] == 1.0F);
        CHECK(water.slots[3].uniform.optics_params == frame_vec4{});
        CHECK(water.slots[4].uniform.shore_glint[3] == 0.25F);
        CHECK(water.slots[4].uniform.surf_shape[2] == 1.5F);
        CHECK(water.slots[4].uniform.fft_params[0] == 0.0F);
        CHECK(water.bounded.meshes == std::vector<uint64_t>{40, 41});
        REQUIRE(water.bounded.transforms.size() == 2);
        CHECK(water.bounded.transforms[0].local_to_render[15] == 105.0F);
        CHECK(water.bounded.transforms[1].local_to_render[0] == 190.0F);
        CHECK(water.bounded.transforms[1].render_to_local[15] == -205.0F);
        CHECK(water.bounded.transforms[1].unread == std::array<float, 32>{});
        // A plane with the look of the first surface would dim what lies below it.
        CHECK(frame.images.lighting.water.empty());
    }

    TEST_CASE("BodiesThatDimReceiversBecomeRecordsInQueueOrder") {
        water_packet packet;
        packet.view.render_origin[0] = 100.0F;
        packet.view.render_origin[1] = 2.0F;
        std::ranges::copy(std::array{0.5F, 0.25F, 0.125F, 1.0F}, packet.looks[0].absorption);
        std::ranges::copy(std::array{3.0F, 2.0F, 1.0F, 1.0F}, packet.looks[0].column_extinction);
        packet.looks[0].underwater_penumbra_per_metre = 0.5F;
        packet.looks[1].absorption[2] = 0.75F;
        for (auto& plane : packet.planes) {
            std::ranges::copy(std::array{104.0F, 6.0F, -8.0F}, plane.center);
            std::ranges::copy(std::array{2.0F, 1.0F}, plane.half_extents);
        }
        packet.planes[0].floor_y = -1.0F;
        packet.planes[2].has_floor = 1;
        packet.planes[2].floor_y = 7.0F;
        const auto records = [&] { return packet.prepare().images.lighting.water; };
        constexpr float none = std::numeric_limits<float>::lowest();

        auto water = records();
        REQUIRE(water.size() == 2);
        // The flag alone gives a body its bottom, and one that stands above its surface still counts.
        CHECK(water[0] == water_volume_record{2, -9, 6, -7, 4, none, {3, 2, 1}, 0.5F});
        CHECK(water[1] == water_volume_record{2, -9, 6, -7, 4, 5, {3, 2, 1}, 0.5F});

        packet.looks[0].column_extinction[3] = 0.0F;
        packet.looks[1].underwater_sunlight = 1;
        water = records();
        REQUIRE(water.size() == 1);
        CHECK(water[0] == water_volume_record{2, -9, 6, -7, 4, none, {0, 0, 0.75F}, 0.0F});
    }

    TEST_CASE("EveryOptedInBodyIsCountedAndOnlyProceduralOnesGetALayer") {
        water_packet packet;
        packet.settings.light_direction[1] = -1.0F;
        for (auto& look : packet.looks) {
            look.underwater_caustics = 1;
            look.caustic_strength = 1.0F;
        }
        packet.looks[1].wave_source = KHAOZ_RENDER_WATER_FFT_OCEAN;
        for (auto& plane : packet.planes)
            std::ranges::copy(std::array{2.0F, 1.0F}, plane.half_extents);
        const auto plan = [&](uint32_t held_layers = 0) {
            frame_packet decoded;
            khaoz_render_refusal refusal{};
            REQUIRE(read_frame_packet(&packet, sizeof(packet), decoded, refusal));
            decoded.caustic_atlas_layers = held_layers;
            water_caustic_images caustics;
            caustics.pack(decoded);
            return caustics;
        };
        const auto counts = [](const water_caustic_images& caustics) {
            const auto& total = caustics.plan.counts();
            return std::array{total.opted_in_planes, total.drawn_planes, total.ocean_planes, total.overflow_planes,
                              total.layers};
        };
        using expected = std::array<uint32_t, 5>;

        auto caustics = plan();
        CHECK(counts(caustics) == expected{3, 2, 1, 0, 2});
        CHECK(caustics.atlas_layers == 2);
        REQUIRE(caustics.slots.size() == 2);
        CHECK(caustics.slots[1].uniform.atlas == frame_vec4{1.0F, 2.0F, 1.0F, 0.0F});
        // The atlases never shrink, and every reader addresses all their layers.
        caustics = plan(4);
        CHECK(caustics.slots[1].uniform.atlas == frame_vec4{1.0F, 4.0F, 1.0F, 0.0F});
        CHECK(caustics.receiver_window()[3] == 4.0F);

        // A sun below the horizon draws nothing, and the atlases still make room.
        packet.settings.light_direction[1] = 0.0F;
        caustics = plan();
        CHECK(counts(caustics) == expected{3, 0, 1, 0, 0});
        CHECK(caustics.atlas_layers == 2);
        CHECK(caustics.slots.empty());
        packet.looks[0].caustic_strength = 0.0F;
        caustics = plan();
        CHECK(counts(caustics) == expected{3, 0, 1, 0, 0});
        CHECK(caustics.atlas_layers == 0);
        packet.looks[0].underwater_caustics = packet.looks[1].underwater_caustics = 0;
        CHECK(counts(plan()) == expected{});
    }

    TEST_CASE("TheColumnNoiseMovesOnlyWhileAFrameResolves") {
        water_packet packet;
        packet.looks[1].column_extinction[3] = 1.0F;
        packet.view.frame_index = 70;
        frame_packet decoded;
        khaoz_render_refusal refusal{};
        REQUIRE(read_frame_packet(&packet, sizeof(packet), decoded, refusal));
        const auto phase = [&] {
            prepared_frame frame;
            decoded.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
            return frame.images.water.slots.at(1).uniform.column_albedo[3];
        };
        CHECK(phase() == 0.0F);
        decoded.quality.flags |= KHAOZ_RENDER_QUALITY_TEMPORAL_RESOLVE;
        CHECK(phase() == 6.0F);
    }

    TEST_CASE("PlanesCarryTheFieldsThatAreStillLive") {
        static constexpr uint64_t live = 7, atlas = 8;
        water_packet packet;
        packet.header.block_count = 7;
        packet.view.render_origin[0] = 100.0F;
        packet.view.render_origin[1] = 2.0F;
        packet.bathymetry = {live, {40.0F, -8.0F}, {16.0F, 4.0F}};
        packet.optics[0] = {live, {96.0F, 2.5F, -4.0F}, {8.0F, 32.0F}, 0};
        packet.optics[1] = {atlas, {100.0F, 1.0F, 6.0F}, {4.0F, 2.0F}, 0};
        packet.planes[0].optics = 0;
        packet.planes[2].optics = 1;
        const auto pack = [&] {
            frame_packet decoded;
            khaoz_render_refusal refusal{};
            REQUIRE(read_frame_packet(&packet, sizeof(packet), decoded, refusal));
            decoded.water_fields.resolve = [](const void*, khaoz_assets_kind kind,
                                              uint64_t key) noexcept -> std::optional<water_field_facts> {
                if (key == live)
                    return kind == KHAOZ_ASSETS_WATER_BATHYMETRY
                               ? water_field_facts{64, 64, 0}
                               : water_field_facts{5, 9, KHAOZ_ASSETS_WATER_OPTICS_BILINEAR};
                if (key == atlas && kind == KHAOZ_ASSETS_WATER_OPTICS)
                    return water_field_facts{16, 3, KHAOZ_ASSETS_WATER_OPTICS_TRIANGLES};
                return std::nullopt;
            };
            prepared_frame frame;
            decoded.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
            return frame.images.water;
        };
        auto water = pack();
        CHECK(water.bathymetry_key == live);
        CHECK(water.optics_keys == std::vector{live, atlas});
        REQUIRE(water.draws.size() == 3);
        CHECK(water.draws[0] == water_draw{0, water_route::grid, 0, live, false});
        CHECK(water.draws[1] == water_draw{1, water_route::quad, 0});
        CHECK(water.draws[2] == water_draw{2, water_route::grid, 1, atlas, true});
        for (const auto& slot : water.slots) {
            // Absolute, because the shader adds the render origin back before it looks up a depth.
            CHECK(slot.uniform.bathymetry_rect == frame_vec4{24.0F, -12.0F, 0.03125F, 0.125F});
            CHECK(slot.uniform.surf_shape[3] == 0.5F);
        }
        CHECK(water.slots[0].uniform.optics_rect == frame_vec4{-4.0F, -4.0F, 0.125F, 0.03125F});
        CHECK(water.slots[0].uniform.optics_params == frame_vec4{0.5F, 1.0F, 5.0F, 9.0F});
        CHECK(water.slots[1].uniform.optics_params == frame_vec4{});
        CHECK(water.slots[2].uniform.optics_rect == frame_vec4{0.0F, 6.0F, 0.25F, 0.5F});
        CHECK(water.slots[2].uniform.optics_params == frame_vec4{-1.0F, 2.0F, 16.0F, 3.0F});

        packet.bathymetry.field_key = packet.optics[0].field_key = atlas + 1;
        water = pack();
        CHECK(water.bathymetry_key == 0);
        CHECK(water.optics_keys == std::vector{atlas});
        REQUIRE(water.draws.size() == 2);
        CHECK(water.draws[1] == water_draw{2, water_route::grid, 0, atlas, true});
        CHECK(water.slots[0].uniform.wave_params == frame_vec4{});
        CHECK(water.slots[2].uniform.bathymetry_rect == frame_vec4{});
        CHECK(water.slots[2].uniform.surf_shape[3] == 0.0F);
    }

    TEST_CASE("AnOceanPlaneDescribesTheLiveSpectrumWhereverItLies") {
        static constexpr uint64_t live = 7;
        water_packet packet;
        packet.header.block_count = 6;
        for (std::size_t lane = 0; lane < 16; lane += 5)
            packet.view.view_projection[lane] = 1.0F;
        packet.bathymetry = {live, {0.0F, 0.0F}, {8.0F, 8.0F}};
        packet.settings.parts |= KHAOZ_RENDER_WATER_OCEAN;
        packet.settings.ocean = {live, 1.25F, 40.0F, 2.0F, 0.5F, 0.25F, 0};
        packet.looks[0].wave_source = KHAOZ_RENDER_WATER_FFT_OCEAN;
        packet.looks[0].surf_breaker_index = 0.5F;
        // Far behind the last edge of the view, where a procedural plane is culled.
        packet.planes[0].center[2] = packet.planes[1].center[2] = 90.0F;
        const auto pack = [&] {
            frame_packet decoded;
            khaoz_render_refusal refusal{};
            REQUIRE(read_frame_packet(&packet, sizeof(packet), decoded, refusal));
            decoded.water_fields.resolve = [](const void*, khaoz_assets_kind,
                                              uint64_t key) noexcept -> std::optional<water_field_facts> {
                return key == live ? std::optional{water_field_facts{64, 64, 0}} : std::nullopt;
            };
            decoded.water_fields.resolve_spectrum = [](const void*,
                                                       uint64_t key) noexcept -> std::optional<water_spectrum_facts> {
                if (key != live)
                    return std::nullopt;
                return water_spectrum_facts{64, 2, {250, 60, 0}, {0.5F, 0.25F, 0}, {0.125F, 2, 0}, 3.0F};
            };
            prepared_frame frame;
            decoded.pack(frame, KHAOZ_GPU_BACKEND_VULKAN);
            return frame.images.water;
        };
        auto water = pack();
        CHECK(water.ocean.wanted);
        CHECK_FALSE(water.ocean.mipped);
        CHECK(water.ocean.spectrum.resolution == 64);
        CHECK(water.ocean.settings.foam_bias == 0.5F);
        REQUIRE(water.draws.size() == 2);
        CHECK(water.draws[0] == water_draw{0, water_route::grid, 0});
        const auto& sea = water.slots[0].uniform;
        CHECK(sea.fft_params == frame_vec4{1.0F, 2.0F, 64.0F, 0.0F});
        CHECK(sea.fft_tiles == frame_vec4{250.0F, 60.0F, 0.0F, 0.0F});
        CHECK(sea.fft_variance == frame_vec4{0.5F, 0.25F, 0.0F, 0.0F});
        CHECK(sea.fft_wave == frame_vec4{0.125F, 2.0F, 0.0F, 0.0F});
        CHECK(sea.bathymetry_params[0] == 1.0F);
        CHECK(sea.bathymetry_params[3] == 3.0F);
        CHECK(sea.surf_params[1] == 6.0F);

        // The smaller levels come with the clipmap, and a depth that is not live holds nothing back.
        packet.settings.parts |= KHAOZ_RENDER_WATER_CLIPMAP;
        for (const std::size_t plane : {0, 2}) {
            packet.planes[plane].focus_axes = KHAOZ_RENDER_WATER_NO_FOCUS;
            packet.planes[plane].clipmap_levels = 1;
        }
        packet.bathymetry.field_key = live + 1;
        water = pack();
        CHECK(water.ocean.mipped);
        CHECK(water.draws[1].route == water_route::clipmap);
        CHECK(water.slots[2].uniform.fft_params == frame_vec4{1.0F, 2.0F, 64.0F, 6.0F});
        CHECK(water.slots[2].uniform.bathymetry_params[0] == 0.0F);
        CHECK(water.slots[2].uniform.bathymetry_params[3] == 3.0F);
        CHECK(water.slots[2].uniform.surf_params[1] == 0.0F);

        // A lake beside the sea reads none of it.
        packet.planes[1].center[2] = 0.0F;
        water = pack();
        REQUIRE(water.draws.size() == 3);
        CHECK(water.slots[1].uniform.fft_params == frame_vec4{});
        CHECK(water.slots[1].uniform.fft_tiles == frame_vec4{});
        CHECK(water.slots[1].uniform.bathymetry_params[3] == 0.0F);

        packet.settings.ocean.spectrum_key = live + 1;
        water = pack();
        CHECK(water.ocean.wanted);
        CHECK(water.ocean.spectrum.resolution == 0);
        packet.looks[0].wave_source = KHAOZ_RENDER_WATER_PROCEDURAL;
        CHECK_FALSE(pack().ocean.wanted);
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
        packet.looks[0].column_extinction[0] = 1.5F;
        packet.looks[0].column_extinction[3] = 1.0F;
        packet.looks[0].column_scattering[1] = 0.5F;
        packet.looks[0].column_albedo[2] = 0.25F;
        khaoz_render_refusal refusal{};
        // The raster matrix carries the jitter, so it must not decide which planes are seen.
        std::array<float, 16> raster{};
        raster[12] = 100.0F;
        constexpr std::array light{1.0F, 1.0F, 1.0F, 1.0F};
        water_images water;
        const auto pack = [&] {
            frame_packet decoded;
            REQUIRE(read_frame_packet(&packet, sizeof(packet), decoded, refusal));
            water.pack(decoded, {.raster = raster, .light_color = light, .atmosphere = false, .column_noise = 5.0F});
        };
        pack();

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
        CHECK(water.clipmap_extent == water_clipmap_extent{});
        // The scene color is copied for an unseen plane too, and only a look that lights the column takes the noise.
        CHECK(water.column_planes == 2);
        CHECK(water.slots[1].uniform.column_albedo == frame_vec4{});
        CHECK(water.slots[2].uniform.column_extinction == frame_vec4{1.5F, 0.0F, 0.0F, 1.0F});
        CHECK(water.slots[2].uniform.column_scattering == frame_vec4{0.0F, 0.5F, 0.0F, 0.0F});
        CHECK(water.slots[2].uniform.column_albedo == frame_vec4{0.0F, 0.0F, 0.25F, 5.0F});

        packet.settings.parts |= KHAOZ_RENDER_WATER_CLIPMAP;
        for (auto& plane : packet.planes)
            plane.focus_axes = KHAOZ_RENDER_WATER_NO_FOCUS;
        packet.planes[0].clipmap_levels = 3;
        packet.planes[2].clipmap_levels = 1;
        pack();
        CHECK(water.draws[1] == water_draw{2, water_route::clipmap, 0});
        CHECK(water.grids.empty());
        REQUIRE(water.clipmaps.size() == 1);
        CHECK(water.clipmaps[0].center == frame_vec3{0.0F, 2.5F, 1.25F});
        // The unseen plane keeps room for its three rings of 81 vertices, so its return needs no new buffer.
        CHECK(water.clipmap_extent.planes == 3);
        CHECK(water.clipmap_extent.vertices == 243);
        packet.planes[2].center[2] = 9.0F;
        pack();
        CHECK(water.clipmap_extent == water_clipmap_extent{});
    }
}

} // namespace khaoz::render
