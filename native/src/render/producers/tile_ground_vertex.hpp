#pragma once

#include "model_vertex.hpp"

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

/// Math.Clamp to 0..1, which keeps a NaN.
inline float unit_clamp(float value) noexcept {
    if (value < 0.0F)
        return 0.0F;
    return value > 1.0F ? 1.0F : value;
}

using ground_mesh_vertex = model_vertex;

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
