#include "endpoint_snap.hpp"

#include <algorithm>
#include <cmath>
#include <cstdlib>

namespace khaoz::worlddata::nav {
namespace {

constexpr int64_t lowest = std::numeric_limits<int32_t>::lowest();
constexpr int64_t highest = std::numeric_limits<int32_t>::max();

} // namespace

endpoint_snap::endpoint_snap(const layer& grid, ground_point point, float radius, float snap_radius) noexcept
    : grid_(&grid), point_(point), radius_(radius), query_x_(grid.managed_cell_of(point.x, point.z).x),
      query_z_(grid.managed_cell_of(point.x, point.z).z),
      last_ring_(managed_int(std::ceil(snap_radius / grid.grid.cell_size))), x_(query_x_), z_(query_z_),
      done_(last_ring_ < 0) {}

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
    if (x_ < 0 || x_ >= grid_->grid.width || z_ < 0 || z_ >= grid_->grid.height)
        return;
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

void endpoint_snap::advance() noexcept {
    const auto right = query_x_ + ring_;
    const auto bottom = query_z_ + ring_;
    if (x_ < right) {
        // Only the outer two cells of an inner row lie on this ring.
        x_ = z_ == query_z_ - ring_ || z_ == bottom ? x_ + 1 : right;
        return;
    }
    if (z_ < bottom) {
        ++z_;
        x_ = query_x_ - ring_;
        return;
    }
    // The managed loop refuses even a winner on a ring that ends at the last int.
    if (right == highest || bottom == highest) {
        found_ = false;
        done_ = true;
        return;
    }
    const auto next = ring_ + 1;
    if (found_ || ring_ == last_ring_ || std::min(query_x_, query_z_) - next < lowest ||
        std::max(query_x_, query_z_) + next > highest) {
        done_ = true;
        return;
    }
    ring_ = next;
    x_ = query_x_ - ring_;
    z_ = query_z_ - ring_;
}

} // namespace khaoz::worlddata::nav
