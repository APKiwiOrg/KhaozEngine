#pragma once

#include "manifest_foliage.hpp"
#include "placement.hpp"
#include "product_read.hpp"

#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::worlddata::tiles {

/// Goes on with the first tile of the world behind the last one.
struct tile_window {
    std::int32_t west, south, width, height;
};

/// The world metres of a region. North has the smaller z, and the two far edges belong to the next region.
struct cover_area {
    float min_x, min_z, max_x, max_z;

    /// Two opposite edges can round to the same value.
    [[nodiscard]] bool empty() const noexcept { return min_x == max_x || min_z == max_z; }
    [[nodiscard]] bool holds(planar_point at) const noexcept {
        return at.x >= min_x && at.x < max_x && at.z >= min_z && at.z < max_z;
    }
};

/// The last region of an axis goes on to one past the last tile, where the managed far edge wraps.
[[nodiscard]] cover_area area_of(const fp::FpScope& scope, const product_view& view, region_coord region) noexcept;

/// The tiles that a sample in the area of a region asks for.
[[nodiscard]] tile_window sampled_window(const fp::FpScope& scope, const product_view& view,
                                         region_coord region) noexcept;

/// The tiles at most a reach away from a window on both axes, counted around the ends of the world.
class anchor_range {
  public:
    anchor_range(const tile_window& window, std::int64_t reach) noexcept : window_(window), reach_(reach) {}

    [[nodiscard]] bool holds(std::int32_t x, std::int32_t z) const noexcept;

  private:
    tile_window window_;
    std::int64_t reach_;
};

/// Outside of these anchors no object of the catalog can take a plant from the window.
[[nodiscard]] anchor_range anchors_around(const fp::FpScope& scope, const product_view& view,
                                          const foliage_rows& layers, const tile_window& window);

/// One bit for each tile of a window.
class tile_bits {
  public:
    explicit tile_bits(const tile_window& window);

    /// Marks the tiles of a rectangle, which ends where the world does.
    void mark(const tile_rect& area);
    /// False outside the window.
    [[nodiscard]] bool holds(tile_coord tile) const;

  private:
    tile_window window_;
    std::vector<bool> bits_;
};

/// Rounds as Vector2.Distance does.
[[nodiscard]] float planar_distance(const fp::FpScope& scope, planar_point from, planar_point to) noexcept;

/// What keeps the layers of one plane away from a region.
struct cover_exclusions {
    std::int32_t plane;
    /// The largest one of the layers on this plane.
    float door_clearance;
    tile_bits solid, roofed;
    /// World metres of the doors within that clearance of some point of the region.
    std::vector<planar_point> doors;
};

/// One entry for each plane that a layer stands on.
struct cover_objects {
    std::vector<cover_exclusions> planes;

    [[nodiscard]] const cover_exclusions& on(std::int32_t plane) const&;
    // A cover_source keeps the reference for all its samples, and a temporary would not live that long.
    const cover_exclusions& on(std::int32_t plane) const&& = delete;
};

/// Looks once at each object of the searched regions. The caller has checked the batch.
[[nodiscard]] cover_objects collect_cover_objects(const fp::FpScope& scope, const product_view& view,
                                                  const foliage_rows& layers, region_coord region,
                                                  std::span<const region_coord> searched, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
