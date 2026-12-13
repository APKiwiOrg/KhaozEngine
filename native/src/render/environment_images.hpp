#pragma once

#include "frame_math.hpp"
#include "khaoz/khaoz_render.h"

namespace khaoz::render {

struct atmosphere_uniform {
    frame_vec4 planet, rayleigh, mie, ozone, ground_haze, sun, moon, tint, floors;
    frame_vec4 camera, origin, sun_transmission, moon_transmission, right, up, back;
    frame_vec4 ray, resolution, tone, night_tint, fog_scattering, fog_source, fog_horizon, fog_shadow;
};

struct sky_uniform {
    frame_vec4 horizon, zenith, resolution, ground, horizon_ray, horizon_up;
    std::array<frame_vec4, KHAOZ_RENDER_MAX_SKY_DISCS> disc_color, disc_place, disc_halo, disc_direction;
};

static_assert(sizeof(atmosphere_uniform) == 384);
static_assert(sizeof(sky_uniform) == 608);

struct environment_images {
    atmosphere_uniform atmosphere{};
    sky_uniform sky{};
    std::array<float, std::size_t{KHAOZ_RENDER_IRRADIANCE_COEFFICIENTS} * 3> irradiance{};
    bool has_atmosphere{};
    bool has_sky{};

    void pack(const khaoz_render_frame_view& view, const khaoz_render_environment_settings& environment,
              khaoz_render_post_settings& post) noexcept;
    bool image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept;
};

} // namespace khaoz::render
