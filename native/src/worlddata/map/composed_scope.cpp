#include "composed_source.hpp"

#include "resource_pose.hpp"
#include "surface_scope.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {

namespace {

void localize(const membership_rect& rectangle, space_pose transform, const std::optional<space_pose>& from,
              space_scope& result) noexcept {
    const fp::FpScope fp;
    const auto [sine, cosine] = yaw_sin_cos(fp, transform.yaw_radians);
    const auto [from_sine, from_cosine] = from ? yaw_sin_cos(fp, from->yaw_radians) : std::pair{0.0, 1.0};
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    double min_x = infinity, min_z = infinity, max_x = -infinity, max_z = -infinity;
    for (const auto x : {rectangle.minimum.x, rectangle.maximum.x})
        for (const auto z : {rectangle.minimum.z, rectangle.maximum.z}) {
            auto dx = x.to_double(fp);
            auto dz = z.to_double(fp);
            if (from) {
                dx *= from->scale;
                dz *= from->scale;
                const auto world_x = from->x + from_cosine * dx + from_sine * dz;
                dz = from->z - from_sine * dx + from_cosine * dz;
                dx = world_x;
            }
            dx -= transform.x;
            dz -= transform.z;
            const auto local_x = (cosine * dx - sine * dz) / transform.scale;
            const auto local_z = (sine * dx + cosine * dz) / transform.scale;
            min_x = std::min(min_x, local_x);
            min_z = std::min(min_z, local_z);
            max_x = std::max(max_x, local_x);
            max_z = std::max(max_z, local_z);
        }
    const double halo = 1.0 / pose_quantum / transform.scale;
    constexpr auto float_infinity = std::numeric_limits<float>::infinity();
    const auto low = [&](double value) { return std::nextafter(static_cast<float>(value - halo), -float_infinity); };
    const auto high = [&](double value) { return std::nextafter(static_cast<float>(value + halo), float_infinity); };
    result.frame = {};
    result.minimum = {low(min_x), low(min_z)};
    result.maximum = {high(max_x), high(max_z)};
    result.min_y.reset();
    result.max_y.reset();
}

} // namespace

lattice_result<space_scope> composed_local_scope(const space_scope& scope, space_pose transform) noexcept {
    membership_rect rectangle{};
    if (const auto status = scope_rectangle(scope, rectangle); status != exact_status::ok)
        return status;
    auto result = scope;
    localize(rectangle, transform, {}, result);
    if (auto error = check_scope(result))
        return std::move(*error);
    return result;
}

exact_status local_search_rectangle(const membership_rect& world, space_pose pose,
                                    const std::optional<space_pose>& from, membership_rect& local) noexcept {
    space_scope scope{};
    localize(world, pose, from, scope);
    return scope_rectangle(scope, local);
}

double search_reach(const fp::FpScope&, const searched_floor& floor) noexcept {
    // window_cells looks up to two cells beside the window, which is less than three to the side of a turned floor.
    const auto cell = floor.cell_metres * floor.scale;
    // composed_local_scope takes the window to the nearest float and one further. In both directions of a turned floor
    // that is less than four steps, and a step is at most 2^-23 of the number. The metre covers the doubles of a pose.
    return std::max(1.0, 4 * floor.farthest_cell * cell / 0x1p23) + 3 * cell;
}

double farthest_cell(const surface_slot_rect& cells) noexcept {
    double farthest = 0;
    for (const auto cell : {cells.min_x, cells.min_z, cells.max_x, cells.max_z})
        farthest = std::max(farthest, std::abs(static_cast<double>(cell)));
    return farthest;
}

} // namespace khaoz::worlddata::map
