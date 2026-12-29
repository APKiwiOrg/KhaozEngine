#pragma once

#include "khaoz/khaoz_nav.h"

#include <cmath>

namespace khaoz::worlddata::nav {

[[nodiscard]] inline bool finite(khaoz_nav_vector vector) noexcept {
    return std::isfinite(vector.x) && std::isfinite(vector.y) && std::isfinite(vector.z);
}

template <class T> [[nodiscard]] T minimum(T a, T b) noexcept { return a < b || (a == b && std::signbit(a)) ? a : b; }

template <class T> [[nodiscard]] T maximum(T a, T b) noexcept { return a > b || (a == b && std::signbit(b)) ? a : b; }

[[nodiscard]] bool touches(khaoz_nav_segment sweep, double left, double bottom, double size, double radius) noexcept;

} // namespace khaoz::worlddata::nav
