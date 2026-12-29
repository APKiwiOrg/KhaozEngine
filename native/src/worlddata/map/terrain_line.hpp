#pragma once

#include "paint_clip.hpp"

namespace khaoz::worlddata::map {

struct terrain_line {
    bool vertical;
    wide_rational slope;
    wide_rational intercept;
    wide_rational height_slope;
    wide_rational height_intercept;

    [[nodiscard]] exact_value coordinate(exact_point point) const noexcept { return vertical ? point.z : point.x; }

    [[nodiscard]] static terrain_line through(paint::arithmetic& math, exact_point first, exact_point last);
};

struct terrain_line_less {
    paint::arithmetic& math;

    [[nodiscard]] bool operator()(const terrain_line& first, const terrain_line& last) const;
};

} // namespace khaoz::worlddata::map
