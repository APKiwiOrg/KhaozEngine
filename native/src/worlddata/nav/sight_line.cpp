#include "sight_line.hpp"

#include "worlddata/tiles/whole_number.hpp"

#include <cstdlib>

namespace khaoz::worlddata::nav {

uint64_t sight_line::axis::start(float from, float to, float cell_size) noexcept {
    cell = tiles::floor_i32(from / cell_size);
    const int64_t last = tiles::floor_i32(to / cell_size);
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

sight_line::sight_line(const layer& grid, float radius, const sight_ends& ends) noexcept
    : grid_(&grid), radius_(radius) {
    const auto start = grid.to_local(ends.from);
    const auto end = grid.to_local(ends.to);
    const auto crossed = x_.start(start.x, end.x, grid.grid.cell_size) + z_.start(start.z, end.z, grid.grid.cell_size);
    left_ = crossed == 0 ? 0 : crossed - 1;
}

uint64_t sight_line::step(uint64_t cells) noexcept {
    const float cell_size = grid_->grid.cell_size;
    uint64_t taken = 0;
    while (left_ != 0 && taken < cells) {
        ++taken;
        --left_;
        if (x_.next <= z_.next)
            x_.advance();
        else
            z_.advance();
        const auto* page = grid_->page_at(x_.cell, z_.cell);
        if (!page || !page->cells[page::offset(x_.cell, z_.cell)].passable(cell_size, radius_)) {
            clear_ = false;
            left_ = 0;
        }
    }
    return taken;
}

} // namespace khaoz::worlddata::nav
