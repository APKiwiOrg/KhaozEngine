#pragma once

#include "khaoz/khaoz_assets.h"

#include <optional>

namespace khaoz::render {

struct water_field_facts {
    uint32_t width;
    uint32_t height;
    uint32_t mode; // khaoz_assets_water_optics_mode, or zero for a bathymetry.
};

// Resolves a packet key to the live field of that kind, or to nothing when the key is stale.
struct water_field_lookup {
    const void* context{};
    std::optional<water_field_facts> (*resolve)(const void*, khaoz_assets_kind, uint64_t key) noexcept {};

    [[nodiscard]] std::optional<water_field_facts> operator()(khaoz_assets_kind kind, uint64_t key) const noexcept {
        return resolve == nullptr ? std::nullopt : resolve(context, kind, key);
    }
};

} // namespace khaoz::render
