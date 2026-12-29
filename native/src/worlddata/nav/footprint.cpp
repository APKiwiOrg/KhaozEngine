#include "footprint.hpp"
#include "footprint_geometry.hpp"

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

std::optional<cell_box> sweep_bounds(khaoz_nav_segment sweep, const capture& capture, double radius) noexcept {
    const auto [from, to] = sweep;
    if (!finite(from) || !finite(to) || !capture.present())
        return std::nullopt;
    const double min_x = minimum(from.x, to.x) - radius;
    const double max_x = maximum(from.x, to.x) + radius;
    const double min_z = minimum(from.z, to.z) - radius;
    const double max_z = maximum(from.z, to.z) + radius;
    if (min_x < capture.min_x || min_z < capture.min_z || max_x >= capture.max_x || max_z >= capture.max_z)
        return std::nullopt;
    const auto x0 = cell_index(min_x, {capture.min_x, capture.cell_size});
    const auto x1 = cell_index(max_x, {capture.min_x, capture.cell_size});
    const auto z0 = cell_index(min_z, {capture.min_z, capture.cell_size});
    const auto z1 = cell_index(max_z, {capture.min_z, capture.cell_size});
    if (!x0 || !x1 || !z0 || !z1)
        return std::nullopt;
    return cell_box{*x0, *x1, *z0, *z1};
}

} // namespace

footprint_request::footprint_request(const map& owner, khaoz_nav_segment sweep, uint32_t areas,
                                     footprint_rule rule) noexcept
    : map_(&owner), sweep_(sweep), areas_(areas), rule_(rule) {}

void footprint_request::start() noexcept {
    const auto bounds = sweep_bounds(sweep_, map_->columns, map_->body.radius);
    if (!bounds) {
        finish(false);
        return;
    }
    bounds_ = *bounds;
    z_ = bounds_.z0;
    low_y_ = minimum(sweep_.from.y, sweep_.to.y);
    high_y_ = maximum(sweep_.from.y, sweep_.to.y);
    rows_.set(sweep_, map_->columns, map_->body.radius, bounds_);
    if (z_ > bounds_.z1)
        finish(true);
    else
        next_ = operation::footprint_row;
}

void footprint_request::step() noexcept {
    switch (next_) {
    case operation::segment_start:
        start();
        break;
    case operation::footprint_row: {
        bottom_ = map_->columns.min_z + z_ * static_cast<double>(map_->columns.cell_size);
        const auto span = rows_.at(bottom_, bounds_.x0, bounds_.x1);
        x_ = span.first;
        last_ = span.last;
        if (x_ > last_)
            finish_row();
        else
            next_ = operation::footprint_column;
        break;
    }
    case operation::footprint_column: {
        const auto size = static_cast<double>(map_->columns.cell_size);
        const double left = map_->columns.min_x + x_ * size;
        const auto touches_column = [&] { return touches(sweep_, {left, bottom_, size}, map_->body.radius); };
        const bool refused = rule_ == footprint_rule::exclusions ? !accepts_column() && touches_column()
                                                                 : touches_column() && !accepts_column();
        if (refused)
            finish(false);
        else if (x_ == last_)
            finish_row();
        else
            ++x_;
        break;
    }
    default:
        break;
    }
}

bool footprint_request::accepts_column() const noexcept {
    constexpr double infinity = std::numeric_limits<double>::infinity();
    const auto column = map_->columns.column(x_, z_);
    const auto& body = map_->body;
    const bool exclusions_only = rule_ == footprint_rule::exclusions;
    if (column.empty())
        return false;
    if (exclusions_only && !areas_)
        return true;
    bool matched = false;
    for (std::size_t i = 0; i < column.size(); ++i) {
        const auto& surface = column[i];
        if (exclusions_only && !(surface.areas & areas_))
            continue;
        const double height = surface.height;
        const double lower = i == 0 ? -infinity : (column[i - 1].height + height) * 0.5;
        const double upper = i + 1 == column.size() ? infinity : (height + column[i + 1].height) * 0.5;
        if (high_y_ < lower || low_y_ > upper)
            continue;
        matched = true;
        if ((surface.areas & areas_) != 0)
            return false;
        const double selected_low = maximum(low_y_, lower);
        const double selected_high = minimum(high_y_, upper);
        if (height - selected_low > body.surface_reach || selected_high - height > body.surface_reach ||
            (body.checks_headroom && surface.headroom < body.height) ||
            (surface.areas & body.required_areas) != body.required_areas || (surface.areas & body.excluded_areas) != 0)
            return false;
    }
    // The shared midpoints and unbounded outer bands leave no gaps in a nonempty column.
    return matched || exclusions_only;
}

void footprint_request::finish_row() noexcept {
    if (z_ == bounds_.z1)
        finish(true);
    else {
        ++z_;
        next_ = operation::footprint_row;
    }
}

void footprint_request::finish(bool accepted) noexcept {
    accepted_ = accepted;
    next_ = operation::done;
}

bool footprint_allows(const map& owner, khaoz_nav_segment sweep, uint32_t areas, footprint_rule rule) noexcept {
    footprint_request request(owner, sweep, areas, rule);
    while (request.next() != operation::done)
        request.step();
    return request.accepted();
}

} // namespace khaoz::worlddata::nav
