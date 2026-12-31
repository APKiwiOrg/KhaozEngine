#pragma once

#include <array>
#include <cmath>

namespace khaoz::render::producers {

struct xyz {
    float x, y, z;
};

inline xyz operator+(xyz a, xyz b) noexcept { return {a.x + b.x, a.y + b.y, a.z + b.z}; }
inline xyz operator-(xyz a, xyz b) noexcept { return {a.x - b.x, a.y - b.y, a.z - b.z}; }
inline xyz operator*(xyz a, float b) noexcept { return {a.x * b, a.y * b, a.z * b}; }
inline xyz operator/(xyz a, float b) noexcept { return {a.x / b, a.y / b, a.z / b}; }
// The managed sum adds a zero fourth lane, which turns a negative zero positive.
inline float dot(xyz a, xyz b) noexcept { return (a.x * b.x + a.y * b.y) + (a.z * b.z + 0.0F); }
inline xyz cross(xyz a, xyz b) noexcept {
    return {a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x};
}
inline xyz normalize(xyz a) noexcept { return a / std::sqrt(dot(a, a)); }
inline float distance(xyz a, xyz b) noexcept { return std::sqrt(dot(a - b, a - b)); }

/// MathF.Min, which hands a NaN on and orders the two zeros.
inline float managed_min(float a, float b) noexcept {
    if (a != b)
        return std::isnan(a) ? a : (a < b ? a : b);
    return std::signbit(a) ? a : b;
}

inline float managed_max(float a, float b) noexcept {
    if (a != b)
        return std::isnan(a) ? a : (b < a ? a : b);
    return std::signbit(b) ? a : b;
}

/// The layout of KhaozEngine.Render3D.ModelVertex.
struct model_vertex {
    xyz position;
    xyz normal;
    std::array<float, 4> color;
    std::array<float, 2> uv;
    std::array<float, 4> tangent;
};
static_assert(sizeof(model_vertex) == 64);

} // namespace khaoz::render::producers
