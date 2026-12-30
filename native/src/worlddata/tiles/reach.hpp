#pragma once

#include "live_flags.hpp"

#include <cstdint>
#include <span>

namespace khaoz::worlddata::tiles {

/// The bits of the managed TileInteractionReachPolicy. With neither one the rule is that of TileReach.
inline constexpr std::uint8_t reach_diagonals = 1, reach_overlap = 2, reach_policy_bits = 3;

/// The tiles that a target covers, with its far edges exclusive.
struct reach_footprint {
    std::int32_t x = 0, z = 0, width = 0, height = 0;
    [[nodiscard]] bool empty() const noexcept { return width <= 0 || height <= 0; }
};

/// The Chebyshev gap between the tile and the footprint, 0 on it.
[[nodiscard]] std::int64_t footprint_distance(const reach_footprint& target, std::int32_t x, std::int32_t z) noexcept;

/// Whether the exclusive far edges fit the signed 32-bit range, which every question below requires.
[[nodiscard]] bool far_edges_fit(const reach_footprint& target) noexcept;

/// Whether a body of size by size tiles at the anchor covers a tile of the footprint.
[[nodiscard]] bool overlaps_footprint(const reach_footprint& target, std::int32_t x, std::int32_t z,
                                      std::int32_t size) noexcept;

/// The anchors from which a body acts on one footprint, for a footprint that is not empty and whose far edges fit.
class reach_rule {
  public:
    reach_rule(const live_flag_plane& flags, std::int32_t agent_size, const reach_footprint& target,
               std::uint8_t policy) noexcept;

    /// Whether the managed Contains answers true for the tile. It builds no list.
    [[nodiscard]] bool contains(std::int32_t x, std::int32_t z) const;

    /// Writes the anchors in their order while they fit, and returns how many there are.
    [[nodiscard]] std::uint64_t anchors(std::int32_t plane, std::span<khaoz_tiles_tile_coord> out) const;

  private:
    [[nodiscard]] bool cardinal(std::int32_t x, std::int32_t z) const;
    [[nodiscard]] bool one_tile(std::int32_t x, std::int32_t z) const;
    [[nodiscard]] bool stands(std::int32_t x, std::int32_t z, std::int32_t size) const noexcept;
    template <typename Visit> void each_one_tile(Visit&& visit) const;

    const live_flag_plane& flags_;
    reach_footprint target_;
    std::int32_t size_;
    std::uint8_t policy_;
};

} // namespace khaoz::worlddata::tiles
