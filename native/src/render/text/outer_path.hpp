#pragma once

#include "contour.hpp"

#include <span>

namespace khaoz::render::text {

// The way around a closed line of straight edges, at a distance outside of it. It crosses itself where the line bends
// inwards. Those loops turn as ink does, so they cover a hole that is narrower than the distance.
[[nodiscard]] contour path_around(std::span<const contour_point> line, float distance);

} // namespace khaoz::render::text
