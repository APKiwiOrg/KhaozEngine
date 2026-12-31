#pragma once

#include "map.hpp"

#include <algorithm>
#include <cstdlib>

namespace khaoz::worlddata::nav {

struct walking_price {
    float orthogonal{}, diagonal{};
};

/// The price of the walking steps between two cells of one grid.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): X and Z follow the NavGrid coordinate order.
[[nodiscard]] inline double walked_span(walking_price price, int dx, int dz) noexcept {
    dx = std::abs(dx);
    dz = std::abs(dz);
    const int diagonals = std::min(dx, dz);
    double span = std::abs(dx - dz) * static_cast<double>(price.orthogonal);
    if (diagonals != 0)
        span += diagonals * static_cast<double>(price.diagonal);
    return span;
}
/// The walking prices on a grid of this cell size.
[[nodiscard]] walking_price walking_prices(float cell_size) noexcept;
[[nodiscard]] double world_distance(ground_point from, ground_point to) noexcept;

/// The walking prices of each layer and the lower bound of the price for a metre, in one metric for all layers.
class search_bound {
  public:
    void build(const map& owner);
    /// Whether all layers place their cells on one grid. The metric then counts steps, otherwise metres in the world.
    [[nodiscard]] bool shared_frame() const noexcept { return shared_frame_; }
    /// Zero turns the estimate off.
    [[nodiscard]] double scale() const noexcept { return scale_; }
    [[nodiscard]] walking_price walking(int32_t layer) const noexcept {
        return prices_[static_cast<std::size_t>(layer)];
    }
    /// The estimate between two cells of a shared frame.
    [[nodiscard]] double priority(node from, node to) const noexcept;
    [[nodiscard]] std::size_t storage_bytes() const noexcept;

  private:
    std::vector<walking_price> prices_;
    double scale_{1.0};
    bool shared_frame_{true};

    void bound_walking(const layer& grid, walking_price price) noexcept;
    [[nodiscard]] double steps(node from, node to) const noexcept;
};

} // namespace khaoz::worlddata::nav
