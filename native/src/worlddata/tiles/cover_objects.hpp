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

/// The tiles that a sample in the area of a region asks for: each one under that area, and the ones around it. Its
/// edges are float world metres, so far from zero the area reaches past the 64 tiles.
[[nodiscard]] tile_window sampled_window(const fp::FpScope& scope, const product_view& view,
                                         region_coord region) noexcept;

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

/// What keeps the layers of one plane away from a region.
struct cover_exclusions {
    std::int32_t plane;
    tile_bits solid, roofed;
    /// World metres.
    std::vector<planar_point> doors;
};

/// One entry for each plane that a layer stands on.
struct cover_objects {
    std::vector<cover_exclusions> planes;

    [[nodiscard]] const cover_exclusions& on(std::int32_t plane) const;
};

/// Looks once at each object of the searched regions, resident or not. The view needs its catalog and a tile size from
/// 0.001 to 1,000 metres, and no layer is null. A null object records a failure.
[[nodiscard]] cover_objects collect_cover_objects(const fp::FpScope& scope, const product_view& view,
                                                  const foliage_rows& layers, region_coord region,
                                                  std::span<const region_coord> searched, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
