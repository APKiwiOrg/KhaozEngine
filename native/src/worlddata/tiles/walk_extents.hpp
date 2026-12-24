#pragma once

#include "catalog.hpp"

#include <optional>
#include <span>

namespace khaoz::worlddata::tiles {

using surface_slots = std::span<const std::optional<catalog_surface>>;

/// Empty for an archetype without a list, which the managed queries treat like an empty one.
[[nodiscard]] inline surface_slots slots_of(const catalog_archetype& archetype) noexcept {
    return archetype.walk_surfaces ? surface_slots(*archetype.walk_surfaces) : surface_slots{};
}

/// Mesh metres about the anchor, before the turn.
struct mesh_extents {
    float min_x, max_x, min_z, max_z;

    /// A NaN is out of order.
    [[nodiscard]] bool ordered() const noexcept { return min_x <= max_x && min_z <= max_z; }
};

/// A missing extent takes half of the footprint as it is before the turn.
[[nodiscard]] inline mesh_extents extents_of(const fp::FpScope&, const catalog_archetype& archetype,
                                             const catalog_surface& surface, float tile_size) noexcept {
    const float half_x = static_cast<float>(archetype.size_x) * tile_size * 0.5F;
    const float half_z = static_cast<float>(archetype.size_z) * tile_size * 0.5F;
    return {surface.min_x.value_or(-half_x), surface.max_x.value_or(half_x), surface.min_z.value_or(-half_z),
            surface.max_z.value_or(half_z)};
}

} // namespace khaoz::worlddata::tiles
