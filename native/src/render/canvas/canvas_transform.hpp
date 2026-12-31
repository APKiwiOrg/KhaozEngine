#pragma once

#include <array>
#include <optional>

namespace khaoz::render::canvas {

using vector = std::array<float, 4>;
using point = std::array<float, 2>;

struct transform {
    vector x{1, 0, 0, 0};
    vector y{0, 1, 0, 0};

    [[nodiscard]] point apply(point p) const noexcept;
    [[nodiscard]] transform then(const transform& outer) const noexcept;
    [[nodiscard]] std::optional<transform> inverse() const noexcept;
    [[nodiscard]] vector enclosing(const vector& bounds) const noexcept;
};

[[nodiscard]] vector intersect(const std::array<vector, 2>& boxes) noexcept;
[[nodiscard]] bool has_area(const vector& bounds) noexcept;

[[nodiscard]] inline bool axis_aligned(const transform& mapping) noexcept {
    return mapping.x[1] == 0 && mapping.y[0] == 0;
}
[[nodiscard]] vector snap_bounds(const transform& mapping, const vector& bounds) noexcept;
[[nodiscard]] point device_inset(const transform& inverse, float pixels) noexcept;

} // namespace khaoz::render::canvas
