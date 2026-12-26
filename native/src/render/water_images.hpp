#pragma once

#include "frame_math.hpp"
#include "khaoz/khaoz_render.h"
#include "water_bounded_images.hpp"
#include "water_clipmap.hpp"
#include "water_field_lookup.hpp"

#include <bit>
#include <vector>

namespace khaoz::render {

struct frame_packet;

// The water shader's parameter block, in its declared order.
struct water_uniform {
    std::array<float, 16> view_projection;
    std::array<float, 16> inverse_view_projection;
    frame_vec4 light_direction, light_color, camera_position, deep_color, shallow_color, horizon_color, wave_params,
        shore_glint, detail_params, sky_horizon, sky_zenith, sky_params, reflect_glint, swell_params, swell_shape,
        absorption, foam_color, foam_params, ripple_spectrum, footprint_params, fft_params, fft_tiles, fft_variance,
        fft_focus, fft_rotation_cosine, fft_rotation_sine, fft_sector, fft_wave, bathymetry_rect, bathymetry_params,
        surf_params, surf_shape, render_origin, sky_ground;
    std::array<frame_vec4, KHAOZ_RENDER_MAX_SKY_DISCS> disc_color, disc_direction, disc_halo;
    frame_vec4 optics_rect, optics_params, column_extinction, column_scattering, column_albedo;
};

struct water_slot {
    water_uniform uniform;
    std::array<float, 36> reserved;
};

static_assert(sizeof(water_uniform) == 1136);
static_assert(sizeof(water_slot) == KHAOZ_RENDER_WATER_PLANE_SLOT_BYTES);

inline constexpr int64_t water_column_noise_phases = 64;
inline constexpr uint32_t water_quad_vertices = 4;
inline constexpr uint32_t water_grid_vertices = KHAOZ_RENDER_WATER_GRID_RESOLUTION * KHAOZ_RENDER_WATER_GRID_RESOLUTION;

static_assert(water_grid_vertices * sizeof(frame_vec3) == KHAOZ_RENDER_WATER_GRID_SLICE_BYTES);

enum class water_route : uint8_t { quad, grid, clipmap };

struct water_draw {
    uint32_t plane;
    water_route route;
    uint32_t slice;
    // The optics field the plane reads, or zero for the scene depth.
    uint64_t optics_key{};
    bool triangles{};

    bool operator==(const water_draw&) const = default;
};

struct water_view {
    std::span<const float, 16> raster;
    std::span<const float, 4> light_color;
    bool atmosphere;
    // The phase of the noise the column samples with. It moves only on a frame that resolves over time.
    float column_noise{};
};

// The levels of a square image down to its last texel.
constexpr uint32_t full_mip_levels(uint32_t resolution) noexcept {
    return static_cast<uint32_t>(std::bit_width(resolution));
}

// The one sea of the view. A queued plane that draws it asks for it, seen or not.
struct water_ocean_frame {
    khaoz_render_water_ocean settings{};
    // Zero without a live spectrum.
    water_spectrum_facts spectrum{};
    bool wanted{};
    // The clipmap grid reads smaller levels where its rings are coarse.
    bool mipped{};
};

struct water_images {
    // One per queued plane, then one per bounded surface.
    std::vector<water_slot> slots;
    std::vector<frame_vec3> quads;
    std::vector<frame_vec3> grids;
    std::vector<water_clipmap_grid> clipmaps;
    // Room for the largest grid any queued plane needs, seen or not. Empty without a clipmap plane in view.
    water_clipmap_extent clipmap_extent;
    std::vector<water_draw> draws;
    // Every queued surface draws, because nothing culls it.
    bounded_water_images bounded;
    // The live bathymetry the slots describe, or zero, and the live optics fields of all queued planes, seen or not.
    uint64_t bathymetry_key{};
    std::vector<uint64_t> optics_keys;
    water_ocean_frame ocean;
    // Queued planes, seen or not, and bounded surfaces whose look lights the column.
    uint32_t column_planes{};
    bool queued{};
    bool supported{};

    [[nodiscard]] std::size_t plane_count() const noexcept { return slots.size() - bounded.meshes.size(); }
    [[nodiscard]] bool draws_nothing() const noexcept { return draws.empty() && bounded.meshes.empty(); }

    void pack(const frame_packet& packet, const water_view& view);
    bool image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept;
};

} // namespace khaoz::render
