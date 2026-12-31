#include "endpoint_snap.hpp"
#include "worlddata/tiles/whole_number.hpp"

#include <algorithm>

namespace khaoz::worlddata::nav {

endpoint_snap::endpoint_snap(const layer& grid, ground_point point, snap_reach reach) noexcept
    : grid_(&grid), point_(point), radius_(reach.radius), query_x_(grid.managed_cell_of(point.x, point.z).x),
      query_z_(grid.managed_cell_of(point.x, point.z).z),
      last_ring_(tiles::ceil_i32(reach.distance / grid.grid.cell_size)) {
    const int64_t right = grid.grid.width - 1;
    const int64_t bottom = grid.grid.height - 1;
    // Rings nearer than the grid or beyond its farthest cell hold none of its cells.
    const auto first = std::max({int64_t{0}, -query_x_, query_x_ - right, -query_z_, query_z_ - bottom});
    // A ring ends the snap where its cells leave the range of an int.
    constexpr int64_t lowest = std::numeric_limits<int32_t>::lowest();
    constexpr int64_t highest = std::numeric_limits<int32_t>::max() - 1;
    last_ring_ = std::min({last_ring_, std::max({query_x_, right - query_x_, query_z_, bottom - query_z_}),
                           std::min(query_x_, query_z_) - lowest, highest - std::max(query_x_, query_z_)});
    done_ = first > last_ring_;
    if (!done_)
        enter(first);
}

uint64_t endpoint_snap::step(uint64_t cells) noexcept {
    uint64_t taken = 0;
    while (!done_ && taken < cells) {
        test();
        advance();
        ++taken;
    }
    return taken;
}

void endpoint_snap::test() noexcept {
    const auto x = static_cast<int>(x_);
    const auto z = static_cast<int>(z_);
    if (!grid_->cell(x, z).passable(grid_->grid.cell_size, radius_))
        return;
    const auto center = grid_->center(x, z);
    const float dx = center.x - point_.x;
    const float dz = center.z - point_.z;
    const float distance = dx * dx + dz * dz;
    if (distance < best_distance_) {
        best_distance_ = distance;
        best_ = center;
        found_ = true;
    }
}

void endpoint_snap::enter(int64_t ring) noexcept {
    ring_ = ring;
    x_ = query_x_ - ring;
    z_ = std::max(int64_t{0}, query_z_ - ring);
    done_ = !settle();
}

void endpoint_snap::advance() noexcept {
    const bool edge = z_ == query_z_ - ring_ || z_ == query_z_ + ring_;
    // Only the outer two cells of an inner row lie on this ring.
    x_ = edge || x_ == query_x_ + ring_ ? x_ + 1 : query_x_ + ring_;
    if (settle())
        return;
    if (found_ || ring_ == last_ring_)
        done_ = true;
    else
        enter(ring_ + 1);
}

// Moves on to the next cell of the ring that lies in the grid.
bool endpoint_snap::settle() noexcept {
    const auto left = query_x_ - ring_;
    const auto right = query_x_ + ring_;
    const auto top = query_z_ - ring_;
    const auto bottom = query_z_ + ring_;
    const auto inside = [&](int64_t x) { return x >= 0 && x < grid_->grid.width; };
    const bool sides = inside(left) || inside(right);
    while (z_ <= std::min(bottom, int64_t{grid_->grid.height} - 1)) {
        if (x_ < 0)
            x_ = z_ == top || z_ == bottom ? 0 : right;
        if (x_ <= right && inside(x_))
            return true;
        // Between the first and the last row only the two sides can lie in the grid.
        z_ = sides ? z_ + 1 : std::max(z_ + 1, bottom);
        x_ = left;
    }
    return false;
}

} // namespace khaoz::worlddata::nav
