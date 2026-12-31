#pragma once

#include "product_read.hpp"

#include <cstdint>

namespace khaoz::worlddata::tiles {

/// Lattice corners of one plane with inclusive edges. A first edge past its last one leaves the range empty.
struct corner_range {
    std::int32_t plane, x0, x1, z0, z1;
    bool operator==(const corner_range&) const = default;
};

struct corner_minimum {
    std::int16_t height_cm;
    /// The corners of the range that a resident region owns or supplies across its seams, each one once.
    std::int64_t corners_read;
    bool operator==(const corner_minimum&) const = default;
};

/// The lowest legacy height of a range, or the signed maximum for an empty one. It scans the resident regions, so the
/// space between them costs nothing. A failed read leaves both values zero.
[[nodiscard]] corner_minimum lowest_corner(const fp::FpScope& scope, const version& snapshot, corner_range range,
                                           product_outcome& outcome);

/// The same through a view the caller already holds.
[[nodiscard]] corner_minimum lowest_corner(const fp::FpScope& scope, const product_view& view, corner_range range,
                                           product_outcome& outcome);

/// World metres on the ground plane.
struct plan_extents {
    double min_x, max_x, min_z, max_z;
};

/// The bounding corners of the resident regions with their far edges, or the corner at the origin without a region.
class loaded_corners {
  public:
    explicit loaded_corners(const product_view& view) noexcept;
    loaded_corners(corner_range bounds, float tile_size) noexcept
        : min_x_(bounds.x0), max_x_(bounds.x1), min_z_(bounds.z0), max_z_(bounds.z1), tile_size_(tile_size) {}

    /// The corners around the extents, clamped to the bounds. NaN takes the lower bound. Tile z runs against world z.
    [[nodiscard]] corner_range under(const fp::FpScope& scope, const plan_extents& extents,
                                     std::int32_t plane) const noexcept;

  private:
    std::int32_t min_x_ = 0, max_x_ = 0, min_z_ = 0, max_z_ = 0;
    float tile_size_;
};

} // namespace khaoz::worlddata::tiles
