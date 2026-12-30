#include "endpoint_snap.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::worlddata::nav {
namespace {

constexpr int64_t lowest = std::numeric_limits<int32_t>::lowest();
constexpr int64_t highest = std::numeric_limits<int32_t>::max();
// The units of more rings than this would not fit into 64 bits.
constexpr int64_t most_rings = int64_t{1} << 30;

// The cells of a ring and of all rings inside it.
uint64_t cells_to(int64_t ring) noexcept {
    const auto side = static_cast<uint64_t>(2 * ring + 1);
    return side * side;
}

} // namespace

endpoint_snap::endpoint_snap(const layer& grid, ground_point point, snap_reach reach) noexcept
    : grid_(&grid), point_(point), radius_(reach.radius), query_x_(grid.managed_cell_of(point.x, point.z).x),
      query_z_(grid.managed_cell_of(point.x, point.z).z),
      last_ring_(std::min({int64_t{managed_int(std::ceil(reach.distance / grid.grid.cell_size))}, most_rings,
                           std::min(query_x_, query_z_) - lowest, highest - std::max(query_x_, query_z_)})) {
    const int64_t right = grid.grid.width - 1;
    const int64_t bottom = grid.grid.height - 1;
    far_ring_ = std::max({query_x_, right - query_x_, query_z_, bottom - query_z_});
    if (last_ring_ < 0) {
        ended_ = true;
        return;
    }
    const auto near_ring = std::max({int64_t{0}, -query_x_, query_x_ - right, -query_z_, query_z_ - bottom});
    if (near_ring != 0)
        missed_ = cells_to(std::min(near_ring - 1, last_ring_));
    ended_ = near_ring > last_ring_;
    enter(near_ring);
}

void endpoint_snap::enter(int64_t ring) noexcept {
    ring_ = ring;
    x_ = query_x_ - ring;
    z_ = query_z_ - ring;
}

uint64_t endpoint_snap::miss(uint64_t cells) noexcept {
    const auto taken = std::min(cells, missed_);
    missed_ -= taken;
    return taken;
}

uint64_t endpoint_snap::step(uint64_t cells) noexcept {
    auto taken = miss(cells);
    while (!ended_ && taken < cells) {
        test();
        advance();
        ++taken;
    }
    return taken + miss(cells - taken);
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
    ended_ = found_ || ring_ == last_ring_ || ring_ >= far_ring_;
    // The managed loop refuses even a winner on a ring that ends at the last int.
    if (right == highest || bottom == highest)
        found_ = false;
    if (!ended_)
        enter(ring_ + 1);
    else if (!found_)
        missed_ = cells_to(last_ring_) - cells_to(ring_);
}

} // namespace khaoz::worlddata::nav
