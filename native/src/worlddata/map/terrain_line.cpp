#include "terrain_line.hpp"

namespace khaoz::worlddata::map {

terrain_line terrain_line::through(paint::arithmetic& math, exact_point first, exact_point last) {
    const auto a = wide_point::from(first);
    const auto b = wide_point::from(last);
    const bool vertical = first.x == last.x;
    const auto& start = vertical ? a.z : a.x;
    const auto& end = vertical ? b.z : b.x;
    const auto length = math.subtract(end, start);
    const auto slope = vertical ? wide_rational{} : math.divide(math.subtract(b.z, a.z), length);
    const auto height_slope = math.divide(math.subtract(b.y, a.y), length);
    return {vertical, slope, vertical ? a.x : math.subtract(a.z, math.multiply(slope, a.x)), height_slope,
            math.subtract(a.y, math.multiply(height_slope, start))};
}

bool terrain_line_less::operator()(const terrain_line& first, const terrain_line& last) const {
    if (first.vertical != last.vertical)
        return first.vertical < last.vertical;
    if (const auto order = math.compare(first.slope, last.slope); order != 0)
        return order < 0;
    if (const auto order = math.compare(first.intercept, last.intercept); order != 0)
        return order < 0;
    if (const auto order = math.compare(first.height_slope, last.height_slope); order != 0)
        return order < 0;
    return math.compare(first.height_intercept, last.height_intercept) < 0;
}

} // namespace khaoz::worlddata::map
