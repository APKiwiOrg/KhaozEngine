#pragma once

#include "khaoz/worlddata/tiles_read.hpp"

#include <cmath>

// These round where Vector3 does in .NET 10, whose software and vector paths give the same bits:
// https://github.com/dotnet/runtime/blob/v10.0.16/src/libraries/System.Private.CoreLib/src/System/Numerics/Vector3.cs
namespace khaoz::worlddata::tiles {

/// The added zero is the fourth lane of the managed vector. It turns a sum of negative zeros positive.
[[nodiscard]] inline float dot(const fp::FpScope&, const vec3& left, const vec3& right) noexcept {
    return (left.x * right.x + left.y * right.y) + (left.z * right.z + 0.0F);
}

/// Both products of a component round before they are subtracted.
[[nodiscard]] inline vec3 cross(const fp::FpScope&, const vec3& left, const vec3& right) noexcept {
    return {left.y * right.z - left.z * right.y, left.z * right.x - left.x * right.z,
            left.x * right.y - left.y * right.x};
}

[[nodiscard]] inline float length(const fp::FpScope& scope, const vec3& value) noexcept {
    return std::sqrt(dot(scope, value, value));
}

/// Divides each component by the length. A zero vector becomes NaN and an overflowing length gives zeros.
[[nodiscard]] inline vec3 normalize(const fp::FpScope& scope, const vec3& value) noexcept {
    const float divisor = length(scope, value);
    return {value.x / divisor, value.y / divisor, value.z / divisor};
}

} // namespace khaoz::worlddata::tiles
