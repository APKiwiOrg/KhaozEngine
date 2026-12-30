#include "sight_line.hpp"
#include "map_ground.hpp"

#include <cmath>
#include <cstdlib>

namespace khaoz::worlddata::nav {

uint64_t sight_line::axis::start(float from, float to, float cell_size) noexcept {
    cell = managed_int(std::floor(from / cell_size));
    const int64_t last = managed_int(std::floor(to / cell_size));
    const float length = to - from;
    if (length > 0.0F) {
        direction = 1;
        stride = cell_size / length;
        next = (static_cast<float>(int64_t{cell} + 1) * cell_size - from) / length;
    } else if (length < 0.0F) {
        direction = -1;
        stride = cell_size / -length;
        next = (static_cast<float>(cell) * cell_size - from) / length;
    }
    return static_cast<uint64_t>(std::abs(last - cell));
}

void sight_line::axis::advance() noexcept {
    next += stride;
    // Rounding can leave a crossing on an axis that has no way to go, and then the cell stays.
    cell = static_cast<int32_t>(int64_t{cell} + direction);
}

sight_line::sight_line(const map_ground& ground, int32_t level, const sight_ends& ends) noexcept
    : ground_(&ground), level_(level) {
    const auto& grid = *ground.owner().layer_at(level);
    const auto start = grid.to_local(ends.from);
    const auto end = grid.to_local(ends.to);
    const auto crossed = x_.start(start.x, end.x, grid.grid.cell_size) + z_.start(start.z, end.z, grid.grid.cell_size);
    left_ = crossed == 0 ? 0 : crossed - 1;
}

uint64_t sight_line::step(uint64_t cells) noexcept {
    uint64_t taken = 0;
    while (left_ != 0 && taken < cells) {
        ++taken;
        --left_;
        if (x_.next <= z_.next)
            x_.advance();
        else
            z_.advance();
        if (!ground_->allowed({level_, x_.cell, z_.cell})) {
            clear_ = false;
            left_ = 0;
        }
    }
    return taken;
}

} // namespace khaoz::worlddata::nav
