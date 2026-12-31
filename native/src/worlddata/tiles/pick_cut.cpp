#include "pick_cut.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>

namespace khaoz::worlddata::tiles {
namespace {

struct cut_axis {
    double render_origin;
    float offset;
    float reciprocal;

    [[nodiscard]] float code(float world) const noexcept {
        const auto relative = static_cast<float>(static_cast<double>(world) - render_origin);
        return (relative - offset) * reciprocal;
    }
};

struct coded_span {
    std::uint32_t x, z;
    int bottom, top;
};

cut_axis axis_x(const khaoz_tiles_pick_cut& cut) noexcept {
    return {cut.origin_x, cut.window_x, cut.inverse_cell_size};
}

cut_axis axis_y(const khaoz_tiles_pick_cut& cut) noexcept { return {cut.origin_y, cut.base_y, cut.inverse_step_y}; }

cut_axis axis_z(const khaoz_tiles_pick_cut& cut) noexcept {
    return {cut.origin_z, cut.window_z, cut.inverse_cell_size};
}

std::optional<coded_span> span_at(const khaoz_tiles_pick_cut& cut, const vec3& point) noexcept {
    const float cx = axis_x(cut).code(point.x);
    const float cz = axis_z(cut).code(point.z);
    const float cells = static_cast<float>(cut.cells);
    if (!(cx >= 0.F && cz >= 0.F && cx < cells && cz < cells))
        return std::nullopt;
    const auto x = static_cast<std::uint32_t>(cx);
    const auto z = static_cast<std::uint32_t>(cz);
    const auto* pixel = cut.texels + (static_cast<std::size_t>(z) * cut.cells + x) * 4;
    const int bottom = pixel[0] * 256 + pixel[1];
    const int top = pixel[2] * 256 + pixel[3];
    const float y = axis_y(cut).code(point.y);
    if (!(top > bottom && y >= static_cast<float>(bottom) && y < static_cast<float>(top)))
        return std::nullopt;
    return coded_span{x, z, bottom, top};
}

std::int32_t ordered(float value) noexcept {
    const auto bits = std::bit_cast<std::int32_t>(value);
    return bits < 0 ? std::numeric_limits<std::int32_t>::min() - bits : bits;
}

float from_ordered(std::int32_t value) noexcept {
    return std::bit_cast<float>(value < 0 ? std::numeric_limits<std::int32_t>::min() - value : value);
}

constexpr float infinity = std::numeric_limits<float>::infinity();

struct cut_ray_axis {
    cut_axis axis;
    float start, direction;

    [[nodiscard]] float first_crossing(float boundary, ray_span interval) const noexcept {
        const auto [entry, exit] = interval;
        const auto crossed = [&](float time) {
            const float value = axis.code(start + direction * time);
            return direction > 0.F ? value >= boundary : value < boundary;
        };
        if (direction == 0.F || !crossed(exit))
            return infinity;
        const double exact =
            (axis.render_origin + axis.offset + boundary / static_cast<double>(axis.reciprocal) - start) / direction;
        const float candidate = std::clamp(static_cast<float>(exact), entry, exit);
        if (crossed(candidate)) {
            const float previous = std::nextafter(candidate, -infinity);
            if (previous <= entry || !crossed(previous))
                return candidate;
        } else {
            const float next = std::nextafter(candidate, infinity);
            if (next <= exit && crossed(next))
                return next;
        }

        // Position rounding can keep several adjacent ray times on an inclusive cell edge.
        std::int64_t low = ordered(entry);
        std::int64_t high = ordered(exit);
        while (high - low > 1) {
            const auto middle = static_cast<std::int32_t>(low + (high - low) / 2);
            if (crossed(from_ordered(middle)))
                high = middle;
            else
                low = middle;
        }
        return from_ordered(static_cast<std::int32_t>(high));
    }
};

} // namespace

bool pick_cut_contains(const fp::FpScope&, const khaoz_tiles_pick_cut& cut, const vec3& point) noexcept {
    return span_at(cut, point).has_value();
}

std::optional<float> pick_first_uncut(const fp::FpScope&, const khaoz_tiles_pick_cut& cut, const vec3& origin,
                                      const vec3& direction, ray_span interval) noexcept {
    const cut_ray_axis x{axis_x(cut), origin.x, direction.x};
    const cut_ray_axis y{axis_y(cut), origin.y, direction.y};
    const cut_ray_axis z{axis_z(cut), origin.z, direction.z};
    float time = interval.enter;
    const float exit = interval.leave;
    for (;;) {
        const auto span =
            span_at(cut, {origin.x + direction.x * time, origin.y + direction.y * time, origin.z + direction.z * time});
        if (!span)
            return time;
        if (time == exit)
            return std::nullopt;
        const ray_span remaining{time, exit};
        const float next_x = x.first_crossing(static_cast<float>(span->x + (direction.x > 0.F ? 1U : 0U)), remaining);
        const float next_z = z.first_crossing(static_cast<float>(span->z + (direction.z > 0.F ? 1U : 0U)), remaining);
        const float next_y =
            y.first_crossing(static_cast<float>(direction.y > 0.F ? span->top : span->bottom), remaining);
        time = std::min(next_x, std::min(next_z, next_y));
        if (time == infinity)
            return std::nullopt;
    }
}

} // namespace khaoz::worlddata::tiles
