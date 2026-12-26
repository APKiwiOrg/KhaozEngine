#pragma once

#include "khaoz/khaoz_assets.h"

#include <array>
#include <optional>

namespace khaoz::render {

struct water_field_facts {
    uint32_t width;
    uint32_t height;
    uint32_t mode; // khaoz_assets_water_optics_mode, or zero for a bathymetry.
};

// Per cascade, with zeros past the cascade count.
using cascade_lanes = std::array<float, KHAOZ_ASSETS_WATER_SPECTRUM_MAX_CASCADES>;

struct water_spectrum_facts {
    uint32_t resolution;
    uint32_t cascades;
    cascade_lanes tile_metres;
    cascade_lanes slope_variance;
    cascade_lanes mean_wave_number;
    float significant_height;
};

// Resolves a packet key to the live field of that kind, or to nothing when the key is stale.
struct water_field_lookup {
    const void* context{};
    std::optional<water_field_facts> (*resolve)(const void*, khaoz_assets_kind, uint64_t key) noexcept {};
    std::optional<water_spectrum_facts> (*resolve_spectrum)(const void*, uint64_t key) noexcept {};

    [[nodiscard]] std::optional<water_field_facts> operator()(khaoz_assets_kind kind, uint64_t key) const noexcept {
        return resolve == nullptr ? std::nullopt : resolve(context, kind, key);
    }
    [[nodiscard]] std::optional<water_spectrum_facts> spectrum(uint64_t key) const noexcept {
        return resolve_spectrum == nullptr ? std::nullopt : resolve_spectrum(context, key);
    }
};

} // namespace khaoz::render
