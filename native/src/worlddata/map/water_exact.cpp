#include "water_exact.hpp"

#include "paint_clip.hpp"
#include "resource_pose.hpp"

#include <algorithm>
#include <array>

namespace khaoz::worlddata::map {

wide_rational water_exact_storage::keep(const wide_rational& value) {
    const auto parts = value.parts();
    const auto numerator = parts.numerator.size();
    const auto denominator = parts.denominator.size();
    if (numerator <= 1 && denominator <= 1)
        return value;
    scratch_.resize(wide_rational_storage::scratch_limbs(std::max(numerator, denominator)));
    const auto retained = (numerator > 1 ? numerator : 0) + (denominator > 1 ? denominator : 0);
    auto* limbs = std::pmr::polymorphic_allocator<std::uint64_t>(&retained_).allocate(retained);
    wide_rational result;
    const auto status = wide_rational::make(parts, {{limbs, retained}, scratch_}, result);
    if (status != exact_status::ok)
        throw paint::precision_error{};
    return result;
}

wide_xz water_exact_storage::keep(const wide_xz& point) { return {keep(point.x), keep(point.z)}; }

wide_point water_exact_storage::keep(const wide_point& point) { return {keep(point.x), keep(point.y), keep(point.z)}; }

wide_rational water_exact_storage::from_double(double value) {
    std::array<std::uint64_t, 17> limbs;
    wide_rational result;
    if (wide_rational::from_double(value, {limbs, {}}, result) != exact_status::ok)
        throw paint::precision_error{};
    return keep(result);
}

exact_xz water_drawing_point(const fp::FpScope& scope, const wide_xz& point) {
    exact_xz exact;
    if (point.try_narrow(exact) == exact_status::ok)
        return exact;
    const auto coordinate = [&](const wide_rational& value) {
        return paint::take(freeze_coordinate(scope, value.to_double(scope)));
    };
    return {coordinate(point.x), coordinate(point.z)};
}

} // namespace khaoz::worlddata::map
