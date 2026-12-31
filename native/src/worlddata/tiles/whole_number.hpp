#pragma once

#include <cmath>
#include <cstdint>
#include <limits>

#if defined(__x86_64__) || defined(_M_X64)
#include <emmintrin.h>
#endif

namespace khaoz::worlddata::tiles {

/// Truncates toward zero, saturates past the signed 32-bit range and maps NaN to zero.
[[nodiscard]] inline std::int32_t truncate_i32(float value) noexcept {
    if (std::isnan(value))
        return 0;
    if (value >= 0x1p31F)
        return std::numeric_limits<std::int32_t>::max();
    if (value < -0x1p31F)
        return std::numeric_limits<std::int32_t>::min();
    return static_cast<std::int32_t>(value);
}

// SSE2 has no instruction that rounds a float to a float, so std::floor is a call there. Its conversions round, and
// answer the least int32 for everything that they cannot hold.

/// truncate_i32 of the floor.
[[nodiscard]] inline std::int32_t floor_i32(float value) noexcept {
#if defined(__x86_64__) || defined(_M_X64)
    const std::int32_t whole = _mm_cvttss_si32(_mm_set_ss(value));
    if (whole != std::numeric_limits<std::int32_t>::min())
        return whole - (static_cast<float>(whole) > value ? 1 : 0);
#endif
    return truncate_i32(std::floor(value));
}

/// truncate_i32 of the ceiling.
[[nodiscard]] inline std::int32_t ceil_i32(float value) noexcept {
#if defined(__x86_64__) || defined(_M_X64)
    const std::int32_t whole = _mm_cvttss_si32(_mm_set_ss(value));
    if (whole != std::numeric_limits<std::int32_t>::min())
        return whole + (static_cast<float>(whole) < value ? 1 : 0);
#endif
    return truncate_i32(std::ceil(value));
}

/// truncate_i32 of the nearest whole number in the rounding mode in force.
[[nodiscard]] inline std::int32_t nearest_i32(float value) noexcept {
#if defined(__x86_64__) || defined(_M_X64)
    const std::int32_t whole = _mm_cvtss_si32(_mm_set_ss(value));
    if (whole != std::numeric_limits<std::int32_t>::min())
        return whole;
#endif
    return truncate_i32(std::nearbyint(value));
}

} // namespace khaoz::worlddata::tiles
