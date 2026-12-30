#pragma once

#include "map.hpp"

namespace khaoz::worlddata::nav {

/// How wide a body is, and how far its point may move to an open cell.
struct snap_reach {
    float radius, distance;
};

/// Finds the open cell of a plain grid nearest to a point, ring by ring around the point's own cell. The first ring
/// with an open cell wins, and in it the nearest centre, the earlier one in Z then X order on a tie. Rings that miss
/// the grid count their cells and look at none.
class endpoint_snap {
  public:
    endpoint_snap(const layer& grid, ground_point point, snap_reach reach) noexcept;
    [[nodiscard]] bool done() const noexcept { return ended_ && missed_ == 0; }
    /// Takes up to that many cells, also those outside the grid. Returns how many it took.
    uint64_t step(uint64_t cells) noexcept;
    [[nodiscard]] bool found() const noexcept { return found_; }
    [[nodiscard]] bool own_cell() const noexcept { return found_ && ring_ == 0; }
    [[nodiscard]] ground_point center() const noexcept { return best_; }

  private:
    void enter(int64_t ring) noexcept;
    void test() noexcept;
    void advance() noexcept;
    uint64_t miss(uint64_t cells) noexcept;

    const layer* grid_;
    ground_point point_, best_{};
    float radius_, best_distance_{std::numeric_limits<float>::infinity()};
    int64_t query_x_, query_z_, last_ring_, far_ring_, ring_{}, x_{}, z_{};
    uint64_t missed_{};
    bool found_{}, ended_{};
};

} // namespace khaoz::worlddata::nav
