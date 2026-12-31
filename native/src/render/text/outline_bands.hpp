#pragma once

#include "contour.hpp"

#include <span>
#include <vector>

namespace khaoz::render::text {

// Closed lines of straight edges, one after the other, and how many points each has.
struct flat_outline {
    std::vector<contour_point> points;
    std::vector<int> counts;

    void add(std::span<const contour_point> line);
};

// Adds a band along the outside of each edge of a closed line, and a corner where two bands leave a gap. Each part runs
// clockwise as ink does, so it covers a hole that is narrower than the band instead of turning it over.
void add_bands(std::span<const contour_point> line, float width, flat_outline& parts);

} // namespace khaoz::render::text
