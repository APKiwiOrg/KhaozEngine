#pragma once

#include <cmath>

namespace khaoz::worlddata::map {

/// Math.Min of the runtime, which orders the two zeros. The callers pass no NaN.
template <typename Number> [[nodiscard]] Number managed_min(Number left, Number right) noexcept {
    if (left != right)
        return left < right ? left : right;
    return std::signbit(left) ? left : right;
}

/// Math.Max of the runtime, with the same rules.
template <typename Number> [[nodiscard]] Number managed_max(Number left, Number right) noexcept {
    if (left != right)
        return left > right ? left : right;
    return std::signbit(right) ? left : right;
}

} // namespace khaoz::worlddata::map
