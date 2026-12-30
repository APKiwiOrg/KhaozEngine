#pragma once

#include "tile_ground_vertex.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <vector>

namespace khaoz::render::producers {

/// The vertices of one tile or coarse cell. Every triangle has three of its own, so a vertex ordinal is its index.
struct ground_range {
    std::uint32_t first;
    std::uint32_t count;
    std::uint32_t flags;
};

/// Flags of a full detail range and of a coarse cell.
namespace ground_range_flag {
inline constexpr std::uint32_t drawn = 1;
inline constexpr std::uint32_t south = 1;
inline constexpr std::uint32_t east = 2;
inline constexpr std::uint32_t north = 4;
inline constexpr std::uint32_t west = 8;
inline constexpr std::uint32_t compatible = 16;
/// A split coarse cell marks its drawn tiles from this bit on, row by row from the south.
inline constexpr std::uint32_t tile_shift = 16;
} // namespace ground_range_flag

struct ground_mesh {
    std::vector<ground_mesh_vertex> vertices;
    std::vector<ground_range> ranges;
};

/// Appends triangles, replacing their normals with the face normal when the mesh is flat shaded.
class ground_triangles {
  public:
    ground_triangles(std::vector<ground_mesh_vertex>& into, bool smooth_normals) noexcept
        : into_(into), smooth_(smooth_normals) {}

    void add(const ground_mesh_vertex& a, const ground_mesh_vertex& b, const ground_mesh_vertex& c) {
        std::array<ground_mesh_vertex, 3> corners{a, b, c};
        if (!smooth_) {
            const auto face = face_normal(a.position, b.position, c.position);
            for (auto& vertex : corners)
                vertex.normal = face;
        }
        into_.insert(into_.end(), corners.begin(), corners.end());
    }

    [[nodiscard]] std::uint32_t count() const noexcept { return static_cast<std::uint32_t>(into_.size()); }

  private:
    // The renderer culls nothing, so a face normal is flipped up rather than the winding reversed.
    static xyz face_normal(xyz a, xyz b, xyz c) noexcept {
        const auto normal_to = cross(b - a, c - a);
        if (dot(normal_to, normal_to) <= 0.0F)
            return {0.0F, 1.0F, 0.0F};
        const auto unit = normalize(normal_to);
        return unit.y < 0.0F ? xyz{-unit.x, -unit.y, -unit.z} : unit;
    }

    std::vector<ground_mesh_vertex>& into_;
    bool smooth_;
};

} // namespace khaoz::render::producers
