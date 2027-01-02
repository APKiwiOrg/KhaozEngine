#pragma once

#include "khaoz/khaoz_nav.h"

#include <cmath>

namespace khaoz::worlddata::nav {

[[nodiscard]] inline bool finite(khaoz_nav_vector vector) noexcept {
    return std::isfinite(vector.x) && std::isfinite(vector.y) && std::isfinite(vector.z);
}

template <class T> [[nodiscard]] T minimum(T lhs, T rhs) noexcept {
    return lhs < rhs || (lhs == rhs && std::signbit(lhs)) ? lhs : rhs;
}

template <class T> [[nodiscard]] T maximum(T lhs, T rhs) noexcept {
    return lhs > rhs || (lhs == rhs && std::signbit(rhs)) ? lhs : rhs;
}

struct column_square {
    double left, bottom, size;
};

/// The square of the distance from a line to a column, or zero where the line runs through it.
[[nodiscard]] double squared_distance(khaoz_nav_segment sweep, column_square column) noexcept;

[[nodiscard]] inline bool touches(khaoz_nav_segment sweep, column_square column, double radius) noexcept {
    return squared_distance(sweep, column) <= radius * radius;
}

} // namespace khaoz::worlddata::nav
