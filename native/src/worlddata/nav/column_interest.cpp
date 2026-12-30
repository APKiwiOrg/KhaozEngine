#include "column_interest.hpp"
#include "footprint_geometry.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::worlddata::nav {
namespace {

struct capture_axis {
    float origin, limit, size;
    int count;
};

axis_span covered(double lower, double upper, capture_axis axis) noexcept {
    if (!std::isfinite(lower) || !std::isfinite(upper))
        return {0, 0, true};
    const double first = std::floor((lower - axis.origin) / axis.size);
    const double last = std::floor((upper - axis.origin) / axis.size);
    const bool outside = lower < axis.origin || upper >= axis.limit || first < 0.0 || last >= axis.count;
    if (last < 0.0 || first >= axis.count)
        return {0, 0, outside};
    return {static_cast<std::size_t>(std::max(0.0, first)),
            static_cast<std::size_t>(std::min(last, axis.count - 1.0)) + 1, outside};
}

float centre(int index, grid_axis axis) noexcept {
    return axis.origin + (static_cast<float>(index) + 0.5F) * axis.size;
}

template <class Project>
std::vector<axis_span> neighbour_spans(int cells, grid_axis grid, double radius, Project project) {
    std::vector<axis_span> result;
    result.reserve(static_cast<std::size_t>(cells));
    // Rounded adjacent centers can be farther apart than the nominal cell size.
    for (int index = 0; index < cells; ++index)
        result.push_back(project(static_cast<double>(centre(index - 1, grid)) - radius,
                                 static_cast<double>(centre(index + 1, grid)) + radius));
    return result;
}

} // namespace

column_interest::column_interest(const capture& columns, uint32_t areas)
    : columns_(&columns), intrinsic_(areas == 0), stride_(static_cast<std::size_t>(columns.width) + 1),
      prefix_(stride_ * (static_cast<std::size_t>(columns.height) + 1)) {
    for (std::size_t z = 0; z < static_cast<std::size_t>(columns.height); ++z) {
        uint32_t running = 0;
        const auto* previous = prefix_.data() + z * stride_;
        auto* row = prefix_.data() + (z + 1) * stride_;
        for (std::size_t x = 0; x < stride_ - 1; ++x) {
            const auto index = z * (stride_ - 1) + x;
            const auto start = columns.starts[index];
            const auto end = columns.starts[index + 1];
            const bool relevant = intrinsic_
                                      ? start == end
                                      : std::ranges::any_of(std::span(columns.surfaces).subspan(start, end - start),
                                                            [&](const auto& s) { return (s.areas & areas) != 0; });
            running += static_cast<uint32_t>(relevant);
            row[x + 1] = previous[x + 1] + running;
        }
    }
}

axis_span column_interest::along_x(double lower, double upper) const noexcept {
    return covered(lower, upper, {columns_->min_x, columns_->max_x, columns_->cell_size, columns_->width});
}

axis_span column_interest::along_z(double lower, double upper) const noexcept {
    return covered(lower, upper, {columns_->min_z, columns_->max_z, columns_->cell_size, columns_->height});
}

bool column_interest::may_refuse(column_bounds bounds) const noexcept {
    if (intrinsic_ && (bounds.x.outside || bounds.z.outside))
        return true;
    const auto* first = prefix_.data() + bounds.z.first * stride_;
    const auto* last = prefix_.data() + bounds.z.end * stride_;
    return last[bounds.x.end] - last[bounds.x.first] != first[bounds.x.end] - first[bounds.x.first];
}

bool column_interest::may_refuse(khaoz_nav_segment segment, double radius) const noexcept {
    const auto [from, to] = segment;
    if (!finite(from) || !finite(to))
        return intrinsic_;
    return may_refuse({along_x(minimum(from.x, to.x) - radius, maximum(from.x, to.x) + radius),
                       along_z(minimum(from.z, to.z) - radius, maximum(from.z, to.z) + radius)});
}

layer_interest::layer_interest(const column_interest& interest, const layer& layer, const capture& columns,
                               double radius)
    : interest_(&interest) {
    const auto& grid = layer.grid;
    if (grid.cell_size != columns.cell_size || grid.yaw_radians != 0.0F || grid.cell_yaw_cosine != 1.0F ||
        grid.cell_yaw_sine != 0.0F)
        return;
    x_ = neighbour_spans(grid.width, {grid.origin_x, grid.cell_size}, radius,
                         [&](double low, double high) { return interest.along_x(low, high); });
    z_ = neighbour_spans(grid.height, {grid.origin_z, grid.cell_size}, radius,
                         [&](double low, double high) { return interest.along_z(low, high); });
}

bool layer_interest::may_refuse(direction cell) const noexcept {
    return x_.empty() ||
           interest_->may_refuse({x_[static_cast<std::size_t>(cell.x)], z_[static_cast<std::size_t>(cell.z)]});
}

} // namespace khaoz::worlddata::nav
