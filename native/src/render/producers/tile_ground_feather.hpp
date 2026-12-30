#pragma once

#include "tile_ground_output.hpp"
#include "tile_ground_source.hpp"

#include <cstdint>
#include <utility>
#include <vector>

namespace khaoz::render::producers {

/// The exposed edges of the overlay union around one tile, in tiles from its southwest corner.
class overlay_boundary {
  public:
    overlay_boundary(const tile_ground_source& source, std::int32_t x, std::int32_t z);

    /// From a region local vertex position to the nearest edge, in metres.
    [[nodiscard]] float distance_metres(xyz position, float tile_size) const noexcept;

  private:
    void add_edge(xy a, xy b, xy inside);
    void add_half(xy a, xy b, xy inside);
    [[nodiscard]] bool covered(xy point) const noexcept;

    const tile_ground_source& source_;
    std::int32_t x_, z_;
    std::uint16_t material_;
    std::vector<std::pair<xy, xy>> edges_;
};

/// Samples an inward feather on the surface triangle of the three points, without moving it.
void add_feather(ground_triangles& into, const overlay_boundary& boundary, float tile_size, float width,
                 std::int32_t overlay_slot, const ground_point& a, const ground_point& b, const ground_point& c);

} // namespace khaoz::render::producers
