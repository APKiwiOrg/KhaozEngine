#include "footprint.hpp"
#include "footprint_geometry.hpp"
#include "world_columns.hpp"

#include <cmath>
#include <limits>

namespace khaoz::worlddata::nav {
namespace {

std::optional<int> cell_index(double value, grid_axis grid) noexcept {
    const double cell = std::floor((value - grid.origin) / grid.size);
    if (!(cell >= 0.0 && cell < std::numeric_limits<int>::max()))
        return std::nullopt;
    return static_cast<int>(cell);
}

std::optional<cell_box> sweep_bounds(khaoz_nav_segment sweep, const capture_extent& extent, double radius) noexcept {
    const auto [from, to] = sweep;
    if (!finite(from) || !finite(to))
        return std::nullopt;
    const double min_x = minimum(from.x, to.x) - radius;
    const double max_x = maximum(from.x, to.x) + radius;
    const double min_z = minimum(from.z, to.z) - radius;
    const double max_z = maximum(from.z, to.z) + radius;
    if (min_x < extent.min_x || min_z < extent.min_z || max_x >= extent.max_x || max_z >= extent.max_z)
        return std::nullopt;
    const auto x0 = cell_index(min_x, {extent.min_x, extent.cell_size});
    const auto x1 = cell_index(max_x, {extent.min_x, extent.cell_size});
    const auto z0 = cell_index(min_z, {extent.min_z, extent.cell_size});
    const auto z1 = cell_index(max_z, {extent.min_z, extent.cell_size});
    if (!x0 || !x1 || !z0 || !z1)
        return std::nullopt;
    return cell_box{*x0, *x1, *z0, *z1};
}

} // namespace

template <class Columns>
footprint_request<Columns>::footprint_request(const Columns& columns, khaoz_nav_segment sweep, uint32_t areas,
                                              footprint_rule rule) noexcept
    : columns_(&columns), sweep_(sweep), areas_(areas), rule_(rule) {}

template <class Columns> void footprint_request<Columns>::start() noexcept {
    const auto radius = columns_->body().radius;
    const auto bounds = columns_->present() ? sweep_bounds(sweep_, columns_->extent(), radius) : std::nullopt;
    if (!bounds) {
        finish(false);
        return;
    }
    bounds_ = *bounds;
    z_ = bounds_.z0;
    low_y_ = minimum(sweep_.from.y, sweep_.to.y);
    high_y_ = maximum(sweep_.from.y, sweep_.to.y);
    rows_.set(sweep_, columns_->extent(), radius, bounds_);
    if (z_ > bounds_.z1)
        finish(true);
    else
        next_ = operation::footprint_row;
}

template <class Columns> uint32_t footprint_request<Columns>::step(uint32_t columns) noexcept {
    switch (next_) {
    case operation::segment_start:
        start();
        break;
    case operation::footprint_row: {
        bottom_ = columns_->extent().min_z + z_ * static_cast<double>(columns_->extent().cell_size);
        const auto span = rows_.at(bottom_, bounds_.x0, bounds_.x1);
        row_.begin(*columns_, z_);
        x_ = span.first;
        last_ = span.last;
        if (x_ > last_)
            finish_row();
        else
            next_ = operation::footprint_column;
        break;
    }
    case operation::footprint_column:
        return step_columns(columns);
    default:
        break;
    }
    return 1;
}

template <class Columns> uint32_t footprint_request<Columns>::step_columns(uint32_t count) noexcept {
    const bool full = rule_ == footprint_rule::full;
    auto x = x_;
    for (uint32_t taken = 1;; ++taken, ++x) {
        // Nearly every column holds one surface and is accepted, so its rule runs here and before the dearer geometry.
        const auto column = row_.at(x);
        const bool accepted = full && column.size() == 1 ? fits(column.surface(0), low_y_, high_y_) : accepts(column);
        if (!accepted) {
            x_ = x;
            if (columns_->waits())
                return taken - 1;
            const auto& extent = columns_->extent();
            const auto size = static_cast<double>(extent.cell_size);
            if (touches(sweep_, {extent.min_x + x * size, bottom_, size}, columns_->body().radius)) {
                row_.require(x);
                if (columns_->waits())
                    return taken - 1;
                finish(false);
                return taken;
            }
        }
        if (x == last_) {
            finish_row();
            return taken;
        }
        if (taken == count) {
            x_ = x + 1;
            return taken;
        }
    }
}

/// Whether the part of the way between two heights that belongs to a surface fits on it.
template <class Columns>
bool footprint_request<Columns>::fits(const khaoz_nav_surface& surface, double low, double high) const noexcept {
    const auto& body = columns_->body();
    return !(surface.height - low > body.surface_reach || high - surface.height > body.surface_reach ||
             (body.checks_headroom && surface.headroom < body.height) || (surface.areas & areas_) != 0 ||
             (surface.areas & body.required_areas) != body.required_areas ||
             (surface.areas & body.excluded_areas) != 0);
}

template <class Columns>
bool footprint_request<Columns>::accepts(const typename Columns::column& column) const noexcept {
    constexpr double infinity = std::numeric_limits<double>::infinity();
    const auto size = column.size();
    const bool exclusions_only = rule_ == footprint_rule::exclusions;
    if (size == 0)
        return false;
    if (exclusions_only && !areas_)
        return true;
    bool matched = false;
    for (std::size_t i = 0; i < size; ++i) {
        if (exclusions_only && !(column.surface(i).areas & areas_))
            continue;
        const double height = column.height(i);
        const double lower = i == 0 ? -infinity : (column.height(i - 1) + height) * 0.5;
        const double upper = i + 1 == size ? infinity : (height + column.height(i + 1)) * 0.5;
        if (high_y_ < lower || low_y_ > upper)
            continue;
        matched = true;
        if (!fits(column.surface(i), maximum(low_y_, lower), minimum(high_y_, upper)))
            return false;
    }
    // The shared midpoints and unbounded outer bands leave no gaps in a nonempty column.
    return matched || exclusions_only;
}

template <class Columns> void footprint_request<Columns>::finish_row() noexcept {
    if (z_ == bounds_.z1)
        finish(true);
    else {
        ++z_;
        next_ = operation::footprint_row;
    }
}

template <class Columns> void footprint_request<Columns>::finish(bool accepted) noexcept {
    accepted_ = accepted;
    next_ = operation::done;
}

template class footprint_request<map_columns>;
template class footprint_request<world_columns>;

bool footprint_allows(const map& owner, khaoz_nav_segment sweep, uint32_t areas, footprint_rule rule) noexcept {
    const map_columns columns(owner);
    footprint_request request(columns, sweep, areas, rule);
    while (request.next() != operation::done)
        request.step(std::numeric_limits<uint32_t>::max());
    return request.accepted();
}

} // namespace khaoz::worlddata::nav
