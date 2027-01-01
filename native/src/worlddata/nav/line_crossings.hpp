#pragma once

#include "map.hpp"

#include <cmath>
#include <limits>

namespace khaoz::worlddata::nav {

/// The borders between cells that a straight line crosses along one axis, as parts of its length.
class axis_crossings {
  public:
    void start(int cell, int target, float from, float to, grid_axis grid) noexcept {
        const double delta = static_cast<double>(to) - from;
        direction_ = delta > 0.0 ? 1 : delta < 0.0 ? -1 : 0;
        stride_ = direction_ == 0 ? never : grid.size / std::abs(delta);
        next_ = cell == target || direction_ == 0
                    ? never
                    : (grid.origin + (cell + (direction_ > 0 ? 1.0 : 0.0)) * grid.size - from) / delta;
    }
    void crossed(int cell, int target) noexcept { next_ = cell == target ? never : next_ + stride_; }
    /// The step along this axis into the next cell of the line, or none while the other axis comes first.
    [[nodiscard]] int step(const axis_crossings& other) const noexcept { return next_ <= other.next_ ? direction_ : 0; }

  private:
    static constexpr double never = std::numeric_limits<double>::infinity();

    int direction_{};
    double next_{}, stride_{};
};

} // namespace khaoz::worlddata::nav
