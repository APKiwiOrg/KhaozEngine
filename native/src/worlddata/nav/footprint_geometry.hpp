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

[[nodiscard]] bool touches(khaoz_nav_segment sweep, column_square column, double radius) noexcept;

} // namespace khaoz::worlddata::nav
