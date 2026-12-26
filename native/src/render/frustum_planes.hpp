#pragma once

#include "frame_math.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render {

enum class near_plane : uint8_t { tested, skipped };

// The planes of a view-projection with depths from zero to one, in the space the matrix maps from.
class frustum_planes {
  public:
    frustum_planes() = default;
    explicit frustum_planes(std::span<const float, 16> matrix, near_plane near = near_plane::tested) noexcept
        : count_(near == near_plane::tested ? planes_.size() : planes_.size() - 1) {
        const auto column = [&](std::size_t lane) {
            return frame_vec4{matrix[lane], matrix[4 + lane], matrix[8 + lane], matrix[12 + lane]};
        };
        const auto x = column(0);
        const auto y = column(1);
        const auto z = column(2);
        const auto w = column(3);
        for (std::size_t lane = 0; lane < w.size(); ++lane) {
            planes_[0][lane] = w[lane] + x[lane];
            planes_[1][lane] = w[lane] - x[lane];
            planes_[2][lane] = w[lane] + y[lane];
            planes_[3][lane] = w[lane] - y[lane];
            planes_[4][lane] = w[lane] - z[lane];
        }
        planes_[5] = z;
    }

    // Whether the sphere can reach into the frustum. A sphere that is not finite does.
    [[nodiscard]] bool intersects(frame_vec3 center, float radius) const noexcept {
        return std::ranges::none_of(std::span{planes_}.first(count_), [&](const frame_vec4& plane) {
            const float distance = plane[0] * center[0] + plane[1] * center[1] + plane[2] * center[2] + plane[3];
            if (!(distance < 0.0F))
                return false;
            const float scale = plane[0] * plane[0] + plane[1] * plane[1] + plane[2] * plane[2];
            return distance * distance > radius * radius * scale;
        });
    }

  private:
    std::array<frame_vec4, 6> planes_{};
    std::size_t count_{};
};

} // namespace khaoz::render
