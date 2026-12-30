#include "composed_source.hpp"

#include "resource_pose.hpp"
#include "surface_scope.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {

lattice_result<space_scope> composed_local_scope(const space_scope& scope, space_pose transform) noexcept {
    membership_rect rectangle{};
    if (const auto status = scope_rectangle(scope, rectangle); status != exact_status::ok)
        return status;
    const fp::FpScope fp;
    const auto [sine, cosine] = yaw_sin_cos(fp, transform.yaw_radians);
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    double min_x = infinity, min_z = infinity, max_x = -infinity, max_z = -infinity;
    for (const auto x : {rectangle.minimum.x, rectangle.maximum.x})
        for (const auto z : {rectangle.minimum.z, rectangle.maximum.z}) {
            const auto dx = x.to_double(fp) - transform.x;
            const auto dz = z.to_double(fp) - transform.z;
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
    auto result = scope;
    result.frame = {};
    result.minimum = {low(min_x), low(min_z)};
    result.maximum = {high(max_x), high(max_z)};
    result.min_y.reset();
    result.max_y.reset();
    if (auto error = check_scope(result))
        return std::move(*error);
    return result;
}

} // namespace khaoz::worlddata::map
