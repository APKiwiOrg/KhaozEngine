#pragma once

#include "frame_math.hpp"
#include "khaoz/khaoz_render.h"

#include <algorithm>

namespace khaoz::render {

// The vectors the swell and ripple shader code reads by name, so the caustic bands follow the waves the water draws.
struct water_waves {
    frame_vec4 wave_params, detail_params, swell_params, swell_shape, ripple_spectrum, footprint_params;
};

inline water_waves pack_waves(const khaoz_render_water_look& look, float time) noexcept {
    constexpr int32_t maximum_swell_components = 8;
    constexpr int32_t maximum_ripple_components = 12;
    return {
        .wave_params = {look.wave_scale, look.wave_speed, look.normal_strength, time},
        .detail_params = {look.wave_warp_strength, look.detail_fade_distance, look.distant_detail_scale,
                          look.shallow_depth},
        .swell_params = {look.swell_amplitude, look.swell_wavelength, look.swell_direction, look.swell_spread},
        .swell_shape = {look.swell_steepness, look.swell_speed,
                        static_cast<float>(std::clamp(look.swell_components, 1, maximum_swell_components)),
                        look.swell_seed},
        .ripple_spectrum = {static_cast<float>(std::clamp(look.ripple_components, 1, maximum_ripple_components)),
                            look.ripple_lacunarity, look.ripple_gain, look.ripple_seed},
        .footprint_params = {look.footprint_samples, look.variance_to_roughness,
                             managed_max(look.clipmap_band_limit_samples, 1.0F), 0.0F},
    };
}

} // namespace khaoz::render
