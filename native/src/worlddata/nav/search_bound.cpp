#include "search_bound.hpp"

#include <algorithm>
#include <cmath>
#include <cstdlib>

namespace khaoz::worlddata::nav {
namespace {

constexpr float root_two = 0x1.6a09e6p+0F;

double constrain(double scale, float cost, double span) noexcept {
    if (!std::isfinite(cost) || !std::isfinite(span))
        return 0.0;
    if (span == 0.0 || cost >= span)
        return scale;
    if (cost <= 0.0F)
        return 0.0;
    // The division may round up, so the bound takes the next lower double.
    return std::min(scale, std::nextafter(cost / span, -std::numeric_limits<double>::infinity()));
}

bool same_frame(const khaoz_nav_layer& a, const khaoz_nav_layer& b) noexcept {
    return a.origin_x == b.origin_x && a.origin_z == b.origin_z && a.cell_size == b.cell_size &&
           a.yaw_radians == b.yaw_radians && a.cell_yaw_cosine == b.cell_yaw_cosine &&
           a.cell_yaw_sine == b.cell_yaw_sine;
}

} // namespace

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): X and Z follow the NavGrid coordinate order.
double walked_span(walking_price price, int dx, int dz) noexcept {
    dx = std::abs(dx);
    dz = std::abs(dz);
    const int diagonals = std::min(dx, dz);
    double span = std::abs(dx - dz) * static_cast<double>(price.orthogonal);
    if (diagonals != 0)
        span += diagonals * static_cast<double>(price.diagonal);
    return span;
}

walking_price walking_prices(float cell_size) noexcept { return {cell_size, cell_size * root_two}; }

double world_distance(ground_point from, ground_point to) noexcept {
    const double dx = static_cast<double>(from.x) - to.x;
    const double dz = static_cast<double>(from.z) - to.z;
    return std::sqrt(dx * dx + dz * dz);
}

void search_bound::build(const map& owner) {
    if (owner.layers.empty())
        return;
    const auto& frame = owner.layers.front().grid;
    prices_.reserve(owner.layers.size());
    for (const auto& grid : owner.layers) {
        prices_.push_back(walking_prices(grid.grid.cell_size));
        shared_frame_ &= same_frame(grid.grid, frame);
    }
    if (shared_frame_) {
        if (!std::isfinite(prices_.front().diagonal))
            scale_ = 0.0;
    } else {
        for (std::size_t i = 0; i < owner.layers.size(); ++i)
            bound_walking(owner.layers[i], prices_[i]);
    }
    for (const auto& grid : owner.layers)
        for (const auto& entry : grid.pages)
            for (const auto& link :
                 entry ? std::span<const khaoz_nav_link>(entry->links) : std::span<const khaoz_nav_link>{}) {
                const node from{link.from_layer, link.from_x, link.from_z};
                const node to{link.to_layer, link.to_x, link.to_z};
                const double span = shared_frame_ ? steps(from, to)
                                                  : world_distance(owner.layer_at(from.layer)->center(from.x, from.z),
                                                                   owner.layer_at(to.layer)->center(to.x, to.z));
                scale_ = constrain(scale_, link.cost, span);
            }
}

// The centres of neighbours can round apart, so each step counts with its distance in the world.
void search_bound::bound_walking(const layer& grid, walking_price price) noexcept {
    const auto open = [&](int x, int z) { return grid.cell(x, z).clearance != 0; };
    for (int z = 0; z < grid.grid.height; ++z)
        for (int x = 0; x < grid.grid.width; ++x) {
            const auto exits = grid.cell(x, z).exits;
            if (exits == 0 || !open(x, z))
                continue;
            const auto from = grid.center(x, z);
            for (std::size_t i = 0; i < directions.size(); ++i) {
                const auto [dx, dz] = directions[i];
                const bool diagonal = i >= 4;
                if ((exits & (1u << i)) == 0 || (diagonal && !(open(x + dx, z) && open(x, z + dz))))
                    continue;
                scale_ = constrain(scale_, diagonal ? price.diagonal : price.orthogonal,
                                   world_distance(from, grid.center(x + dx, z + dz)));
            }
        }
}

double search_bound::steps(node from, node to) const noexcept {
    return walked_span(prices_.front(), from.x - to.x, from.z - to.z);
}

double search_bound::priority(node from, node to) const noexcept {
    return scale_ == 0.0 ? 0.0 : scale_ * steps(from, to);
}

std::size_t search_bound::storage_bytes() const noexcept {
    return sizeof(*this) + prices_.capacity() * sizeof(walking_price);
}

} // namespace khaoz::worlddata::nav
