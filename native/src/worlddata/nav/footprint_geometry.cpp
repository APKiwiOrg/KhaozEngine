#include "footprint_geometry.hpp"
#include "footprint.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <utility>

namespace khaoz::worlddata::nav {
namespace {

bool clip(double start, double delta, double low, double high, double& enter, double& exit) noexcept {
    if (delta == 0.0)
        return start >= low && start <= high;
    const double a = (low - start) / delta;
    const double b = (high - start) / delta;
    enter = maximum(enter, minimum(a, b));
    exit = minimum(exit, maximum(a, b));
    return enter <= exit;
}

double point_rectangle(double x, double z, double left, double right, double bottom, double top) noexcept {
    const double dx = x - std::clamp(x, left, right);
    const double dz = z - std::clamp(z, bottom, top);
    return dx * dx + dz * dz;
}

double point_segment(double x, double z, khaoz_nav_segment sweep) noexcept {
    const auto [a, b] = sweep;
    const double dx = static_cast<double>(b.x) - a.x;
    const double dz = static_cast<double>(b.z) - a.z;
    const double length = dx * dx + dz * dz;
    const double fraction = length == 0.0 ? 0.0 : std::clamp(((x - a.x) * dx + (z - a.z) * dz) / length, 0.0, 1.0);
    const double gap_x = x - a.x - fraction * dx;
    const double gap_z = z - a.z - fraction * dz;
    return gap_x * gap_x + gap_z * gap_z;
}

} // namespace

bool touches(khaoz_nav_segment sweep, double left, double bottom, double size, double radius) noexcept {
    const auto [a, b] = sweep;
    const double right = left + size;
    const double top = bottom + size;
    double enter = 0.0;
    double exit = 1.0;
    if (clip(a.x, static_cast<double>(b.x) - a.x, left, right, enter, exit) &&
        clip(a.z, static_cast<double>(b.z) - a.z, bottom, top, enter, exit))
        return true;
    double distance = minimum(point_rectangle(a.x, a.z, left, right, bottom, top),
                              point_rectangle(b.x, b.z, left, right, bottom, top));
    distance = minimum(distance, point_segment(left, bottom, sweep));
    distance = minimum(distance, point_segment(left, top, sweep));
    distance = minimum(distance, point_segment(right, bottom, sweep));
    distance = minimum(distance, point_segment(right, top, sweep));
    return distance <= radius * radius;
}

void footprint_rows::set(khaoz_nav_segment sweep, const capture& capture, double radius, cell_box bounds) noexcept {
    auto [from, to] = sweep;
    if (bounds.z1 <= bounds.z0 || static_cast<int64_t>(bounds.x1) - bounds.x0 < 4 || from.z == to.z || bounds.x0 < 0 ||
        bounds.z0 < 0 || bounds.x1 == std::numeric_limits<int>::max() || bounds.z1 == std::numeric_limits<int>::max())
        return;
    const double size = capture.cell_size;
    const double world_x =
        maximum(std::abs(static_cast<double>(capture.min_x)), std::abs(static_cast<double>(capture.max_x)));
    const double world_z =
        maximum(std::abs(static_cast<double>(capture.min_z)), std::abs(static_cast<double>(capture.max_z)));
    const double grid_extent = (std::max(bounds.x1, bounds.z1) + 1.0) * size;
    const double scale = maximum(1.0, maximum(maximum(world_x, world_z), maximum(grid_extent, radius)));
    const double pad = scale * (1.0 / (uint64_t{1} << 40));
    if (!(radius >= 0.0 && std::isfinite(pad) && pad < size * 0.125))
        return;
    if (from.z > to.z)
        std::swap(from, to);
    start_x_ = from.x;
    start_z_ = from.z;
    dx_ = static_cast<double>(to.x) - from.x;
    dz_ = static_cast<double>(to.z) - from.z;
    if (!(dz_ > 0.0))
        return;
    origin_x_ = capture.min_x;
    size_ = size;
    strip_ = radius + pad;
}

column_span footprint_rows::at(double bottom, int first, int last) const noexcept {
    if (strip_ == 0.0)
        return {first, last};
    const double enter = std::clamp((bottom - strip_ - start_z_) / dz_, 0.0, 1.0);
    const double exit = std::clamp((bottom + size_ + strip_ - start_z_) / dz_, 0.0, 1.0);
    const double x_enter = start_x_ + enter * dx_;
    const double x_exit = start_x_ + exit * dx_;
    const double low = (minimum(x_enter, x_exit) - strip_ - origin_x_) / size_;
    const double high = (maximum(x_enter, x_exit) + strip_ - origin_x_) / size_;
    return {static_cast<int>(std::clamp(std::ceil(low) - 1.0, static_cast<double>(first), static_cast<double>(last))),
            static_cast<int>(std::clamp(std::floor(high), static_cast<double>(first), static_cast<double>(last)))};
}

} // namespace khaoz::worlddata::nav
