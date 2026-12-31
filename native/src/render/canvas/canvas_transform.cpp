#include "canvas_transform.hpp"
#include "canvas_primitive.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::render::canvas {

point transform::apply(point p) const noexcept {
    return {x[0] * p[0] + x[1] * p[1] + x[2], y[0] * p[0] + y[1] * p[1] + y[2]};
}

transform transform::then(const transform& outer) const noexcept {
    const auto row = [&](const vector& u) -> vector {
        return {u[0] * x[0] + u[1] * y[0], u[0] * x[1] + u[1] * y[1], u[0] * x[2] + u[1] * y[2] + u[2], 0};
    };
    return {row(outer.x), row(outer.y)};
}

std::optional<transform> transform::inverse() const noexcept {
    const float determinant = x[0] * y[1] - x[1] * y[0];
    if (determinant == 0 || !std::isfinite(determinant))
        return std::nullopt;
    transform inverse{{y[1] / determinant, -x[1] / determinant, 0, 0}, {-y[0] / determinant, x[0] / determinant, 0, 0}};
    const auto offset = inverse.apply({-x[2], -y[2]});
    inverse.x[2] = offset[0];
    inverse.y[2] = offset[1];
    if (!std::ranges::all_of(inverse.x, bounded) || !std::ranges::all_of(inverse.y, bounded))
        return std::nullopt;
    return inverse;
}

vector transform::enclosing(const vector& bounds) const noexcept {
    const auto a = apply({bounds[0], bounds[1]});
    const auto b = apply({bounds[2], bounds[1]});
    const auto c = apply({bounds[0], bounds[3]});
    const auto d = apply({bounds[2], bounds[3]});
    return {std::min({a[0], b[0], c[0], d[0]}), std::min({a[1], b[1], c[1], d[1]}), std::max({a[0], b[0], c[0], d[0]}),
            std::max({a[1], b[1], c[1], d[1]})};
}

vector intersect(const std::array<vector, 2>& boxes) noexcept {
    const auto& [a, b] = boxes;
    return {std::max(a[0], b[0]), std::max(a[1], b[1]), std::min(a[2], b[2]), std::min(a[3], b[3])};
}

bool has_area(const vector& bounds) noexcept { return bounds[0] < bounds[2] && bounds[1] < bounds[3]; }

vector snap_bounds(const transform& mapping, const vector& bounds) noexcept {
    if (!axis_aligned(mapping))
        return bounds;
    const auto snap = [](float first, float last, float scale, float offset) -> point {
        const auto low = std::nearbyint(first * scale + offset);
        auto high = std::nearbyint(last * scale + offset);
        if (last > first && high == low)
            high += std::copysign(1.0F, scale);
        return {(low - offset) / scale, (high - offset) / scale};
    };
    const auto x = snap(bounds[0], bounds[2], mapping.x[0], mapping.x[2]);
    const auto y = snap(bounds[1], bounds[3], mapping.y[1], mapping.y[2]);
    return {x[0], y[0], x[1], y[1]};
}

point device_inset(const transform& inverse, float pixels) noexcept {
    return {pixels * std::hypot(inverse.x[0], inverse.x[1]), pixels * std::hypot(inverse.y[0], inverse.y[1])};
}

} // namespace khaoz::render::canvas
