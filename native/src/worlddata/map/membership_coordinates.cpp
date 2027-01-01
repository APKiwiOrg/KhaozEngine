#include "membership_coordinates.hpp"

#include <cmath>

namespace khaoz::worlddata::map {
namespace {

constexpr std::int64_t world_frame_grid = 128;

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
exact_status axis_world(float local, std::int32_t frame, exact_value& result) noexcept {
    exact_value offset, anchor;
    auto status = exact_value::from_single(local, offset);
    if (status != exact_status::ok)
        return status;
    exact_value::make(static_cast<std::int64_t>(frame) * world_frame_grid, 1, anchor);
    return anchor.add(offset, result);
}

exact_status optional_height(std::optional<float> local, std::optional<exact_value>& result) noexcept {
    if (!local)
        return exact_status::ok;
    return exact_value::from_single(*local, result.emplace());
}

} // namespace

exact_status scope_rectangle(const space_scope& scope, membership_rect& result) noexcept {
    auto status = axis_world(scope.minimum.x, scope.frame.x, result.minimum.x);
    if (status == exact_status::ok)
        status = axis_world(scope.minimum.z, scope.frame.z, result.minimum.z);
    if (status == exact_status::ok)
        status = axis_world(scope.maximum.x, scope.frame.x, result.maximum.x);
    if (status == exact_status::ok)
        status = axis_world(scope.maximum.z, scope.frame.z, result.maximum.z);
    return status;
}

bool membership_rect::contains(exact_xz point) const noexcept {
    return minimum.x <= point.x && point.x <= maximum.x && minimum.z <= point.z && point.z <= maximum.z;
}

bool membership_rect::covers(const membership_rect& other) const noexcept {
    return contains(other.minimum) && contains(other.maximum);
}

bool membership_rect::touches(const membership_rect& other) const noexcept {
    return minimum.x <= other.maximum.x && other.minimum.x <= maximum.x && minimum.z <= other.maximum.z &&
           other.minimum.z <= maximum.z;
}

bool membership_scope::contains(exact_point point) const noexcept {
    return horizontal.contains({point.x, point.z}) && (!low || *low <= point.y) && (!high || point.y <= *high);
}

bool finite(membership_frame_point point) noexcept {
    return std::isfinite(point.x) && std::isfinite(point.y) && std::isfinite(point.z);
}

scope_admission exact_admission(const space_scope& scope, exact_point point) noexcept {
    membership_rect rectangle;
    if (const auto status = scope_rectangle(scope, rectangle); status != exact_status::ok)
        return status;
    if (!rectangle.contains({point.x, point.z}))
        return false;
    std::optional<exact_value> bound;
    if (const auto status = optional_height(scope.min_y, bound); status != exact_status::ok)
        return status;
    if (bound && point.y < *bound)
        return false;
    bound.reset();
    if (const auto status = optional_height(scope.max_y, bound); status != exact_status::ok)
        return status;
    return !bound || point.y <= *bound;
}

exact_status observer_world(membership_frame_point point, exact_point& world) noexcept {
    world = {};
    exact_point result;
    auto status = axis_world(point.x, point.frame.x, result.x);
    if (status == exact_status::ok)
        status = axis_world(point.z, point.frame.z, result.z);
    if (status == exact_status::ok)
        status = exact_value::from_single(point.y, result.y);
    if (status == exact_status::ok)
        world = result;
    return status;
}

exact_status exact_scope(const space_scope& scope, membership_scope& result) noexcept {
    result = {};
    membership_scope converted;
    auto status = scope_rectangle(scope, converted.horizontal);
    if (status == exact_status::ok)
        status = optional_height(scope.min_y, converted.low);
    if (status == exact_status::ok)
        status = optional_height(scope.max_y, converted.high);
    if (status == exact_status::ok)
        result = converted;
    return status;
}

exact_status membership_world(const ground_frame& frame, lattice_address address, exact_xz& point) noexcept {
    exact_value unit;
    const auto value = frame.lattice.cell_unit_metres;
    exact_value::make(value.numerator, value.denominator, unit);
    return world(unit, frame.lattice.rows == row_direction::negative_z, address, point);
}

} // namespace khaoz::worlddata::map
