#pragma once

#include <array>
#include <cmath>
#include <cstdint>

namespace khaoz::render::producers {

struct xy {
    float x, y;
};

inline xy operator+(xy a, xy b) noexcept { return {a.x + b.x, a.y + b.y}; }
inline xy operator-(xy a, xy b) noexcept { return {a.x - b.x, a.y - b.y}; }
inline xy operator*(xy a, float b) noexcept { return {a.x * b, a.y * b}; }
inline float dot(xy a, xy b) noexcept { return a.x * b.x + a.y * b.y; }
inline float length(xy a) noexcept { return std::sqrt(dot(a, a)); }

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

/// Math.Clamp to 0..1, which keeps a NaN.
inline float unit_clamp(float value) noexcept {
    if (value < 0.0F)
        return 0.0F;
    return value > 1.0F ? 1.0F : value;
}

/// The layout of KhaozEngine.Render3D.ModelVertex.
struct ground_mesh_vertex {
    xyz position;
    xyz normal;
    std::array<float, 4> color;
    std::array<float, 2> uv;
    std::array<float, 4> tangent;
};
static_assert(sizeof(ground_mesh_vertex) == 64);

/// The material slots of a tile's corners in the order southwest, southeast, northwest, northeast.
using corner_slots = std::array<std::int32_t, 4>;

inline corner_slots uniform_slots(std::int32_t slot) noexcept { return {slot, slot, slot, slot}; }

/// What one lattice point of a tile carries before a triangle paints it.
struct ground_point {
    xyz position;
    xyz normal;
    corner_slots slots;
    std::array<float, 4> weights;
    float jitter;
};

inline ground_mesh_vertex vertex_of(const ground_point& point) noexcept {
    return {point.position,
            point.normal,
            point.weights,
            {static_cast<float>(point.slots[0]), static_cast<float>(point.slots[1])},
            {static_cast<float>(point.slots[2]), static_cast<float>(point.slots[3]), point.jitter, 0.0F}};
}

/// An overlay triangle reads one material flat: its slot four times and all weight on the first.
inline ground_mesh_vertex vertex_of(const ground_point& point, std::int32_t overlay_slot) noexcept {
    auto painted = point;
    painted.slots = uniform_slots(overlay_slot);
    painted.weights = {1.0F, 0.0F, 0.0F, 0.0F};
    return vertex_of(painted);
}

} // namespace khaoz::render::producers
