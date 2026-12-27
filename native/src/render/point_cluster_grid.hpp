#pragma once

#include "frame_math.hpp"
#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>
#include <cstdint>

namespace khaoz::render {

struct point_cluster_cell {
    int x;
    int y;
    int z;
};

// The near corners of a cluster, x before y, then the far ones.
struct point_cluster_corners {
    std::array<frame_vec3, 8> points{};

    [[nodiscard]] frame_vec3 center() const noexcept;
    // Three corners of the left, right, bottom, top, near and far face.
    [[nodiscard]] std::array<std::array<frame_vec3, 3>, 6> faces() const noexcept;
};

class point_cluster_grid {
  public:
    static constexpr int columns = 16;
    static constexpr int rows = 9;
    static constexpr int slices = 24;
    static constexpr uint32_t cluster_count = columns * rows * slices;
    static constexpr float geometry_epsilon = 1e-4F;
    static constexpr frame_vec4 disabled_depth{0.0F, 0.0F, 0.0F, -1.0F};

    static constexpr std::size_t boundary_index(int x, int y) noexcept {
        return static_cast<std::size_t>(y) * (columns + 1) + static_cast<std::size_t>(x);
    }

    static constexpr std::size_t cluster_index(point_cluster_cell cell) noexcept {
        return (static_cast<std::size_t>(cell.z) * rows + static_cast<std::size_t>(cell.y)) * columns +
               static_cast<std::size_t>(cell.x);
    }

    struct ray {
        frame_vec3 clip_near{};
        frame_vec3 clip_far{};
        float near_depth{};
        float far_depth{};
    };

    [[nodiscard]] bool prepare(const khaoz_render_frame_view& view,
                               const khaoz_render_point_cluster_view& cluster_view) noexcept;
    [[nodiscard]] frame_vec3 point_at_depth(const ray& boundary_ray, float depth) const noexcept;
    [[nodiscard]] point_cluster_corners corners(point_cluster_cell cell) const noexcept;

    std::array<ray, (std::size_t{columns} + 1) * (rows + 1)> rays{};
    std::array<float, slices + 1> slice_depth{};
    frame_vec4 depth{};
    frame_vec3 eye{};
    frame_vec3 forward{};
    float geometry_scale{};

  private:
    bool fused_{};
};

float max_abs(frame_vec3 value) noexcept;

} // namespace khaoz::render
