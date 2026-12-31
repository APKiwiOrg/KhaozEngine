#pragma once

#include <vector>

namespace khaoz::render::text {

struct contour_point {
    float x;
    float y;

    bool operator==(const contour_point&) const = default;
};

// The control points and the points of a closed contour, clockwise around ink with y upwards, as TrueType has them.
using contour = std::vector<contour_point>;

// Moves each edge outwards by the distance. A hole runs the other way around and gets smaller.
void grow(contour& points, float distance);

} // namespace khaoz::render::text
