#pragma once

#include "map.hpp"

namespace khaoz::worlddata::nav {

/// Finds the open cell of a plain grid nearest to a point, ring by ring around the point's own cell. The first ring
/// with an open cell wins, and in it the nearest centre, the earlier one in Z then X order on a tie.
class endpoint_snap {
  public:
    endpoint_snap(const layer& grid, ground_point point, float radius, float snap_radius) noexcept;
    [[nodiscard]] bool done() const noexcept { return done_; }
    /// Tests up to that many cells, also those outside the grid. Returns how many it took.
    uint64_t step(uint64_t cells) noexcept;
    [[nodiscard]] bool found() const noexcept { return found_; }
    [[nodiscard]] bool own_cell() const noexcept { return found_ && ring_ == 0; }
    [[nodiscard]] ground_point center() const noexcept { return best_; }

  private:
    void test() noexcept;
    void advance() noexcept;

    const layer* grid_;
    ground_point point_, best_{};
    float radius_, best_distance_{std::numeric_limits<float>::infinity()};
    int64_t query_x_, query_z_, last_ring_, ring_{}, x_, z_;
    bool found_{}, done_;
};

} // namespace khaoz::worlddata::nav
