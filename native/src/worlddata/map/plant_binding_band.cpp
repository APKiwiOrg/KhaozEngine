#include "plant_ground.hpp"

#include <algorithm>
#include <array>
#include <cmath>

namespace khaoz::worlddata::map {
namespace {

bool legacy_meets_band(const fp::FpScope& scope, const resource_pose* pose, const plant_cell_corners& corners,
                       exact_value lower, exact_value upper) noexcept {
    const auto [small, large] = std::minmax({corners.sw, corners.se, corners.nw, corners.ne});
    exact_value low{}, high{}, magnitude{}, relative{}, absolute{}, pad{};
    if (exact_value::from_single(small, low) != exact_status::ok ||
        exact_value::from_single(large, high) != exact_status::ok ||
        exact_value::from_single(std::max(std::abs(small), std::abs(large)), magnitude) != exact_status::ok ||
        exact_value::make(1, std::int64_t{1} << 20, relative) != exact_status::ok ||
        exact_value::make(1, std::int64_t{1} << 40, absolute) != exact_status::ok ||
        magnitude.multiply(relative, pad) != exact_status::ok || pad.add(absolute, pad) != exact_status::ok ||
        low.subtract(pad, low) != exact_status::ok || high.add(pad, high) != exact_status::ok)
        return true;
    if (pose != nullptr) {
        const auto world_low = pose->height(scope, low), world_high = pose->height(scope, high);
        const auto* first = std::get_if<exact_value>(&world_low);
        const auto* second = std::get_if<exact_value>(&world_high);
        if (first == nullptr || second == nullptr)
            return true;
        const auto ordered = std::minmax(*first, *second);
        low = ordered.first;
        high = ordered.second;
    }
    return low <= upper && high >= lower;
}

} // namespace

bool plant_ground::grid::meets_binding_band(const fp::FpScope& scope, const foliage::binding& binding) const {
    if (binding.kind == foliage::support_kind::surface)
        return true;
    exact_value height{}, above{}, below{}, low{}, high{};
    if (exact_value::from_single(binding.reference_y, height) != exact_status::ok ||
        exact_value::from_single(binding.search_above, above) != exact_status::ok ||
        exact_value::from_single(binding.search_below, below) != exact_status::ok ||
        height.subtract(below, low) != exact_status::ok || height.add(above, high) != exact_status::ok)
        return true;
    for (const auto& compiled : patches) {
        const auto& shape = compiled.world();
        for (const auto& face : shape.faces) {
            const std::array heights{shape.exact[face.a].y, shape.exact[face.b].y, shape.exact[face.c].y};
            const auto [minimum, maximum] = std::ranges::minmax(heights);
            if (minimum <= high && maximum >= low)
                return true;
        }
    }
    return is_imported_frame(surface->ground.frame) &&
           surface->ground.policy == static_cast<std::uint8_t>(presence_policy::legacy_tile_world) &&
           std::ranges::any_of(rows, [&](const auto& row) {
               return legacy_meets_band(scope, coordinates.pose(), row.corners, low, high);
           });
}

} // namespace khaoz::worlddata::map
