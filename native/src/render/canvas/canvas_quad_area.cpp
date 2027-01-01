#include "canvas_quad_area.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::render::canvas {
namespace {

vector inset(vector bounds, float amount) noexcept {
    bounds[0] += amount;
    bounds[1] += amount;
    bounds[2] -= amount;
    bounds[3] -= amount;
    return bounds;
}

bool reliable_device_mapping(const transform& mapping, const vector& bounds) noexcept {
    if (!axis_aligned(mapping))
        return false;
    const auto& [x, y] = mapping;
    return std::max(std::abs(x[0] * bounds[0]), std::abs(x[0] * bounds[2])) + std::abs(x[2]) <= 32768 &&
           std::max(std::abs(y[1] * bounds[1]), std::abs(y[1] * bounds[3])) + std::abs(y[2]) <= 32768;
}

} // namespace

vector pixel_extent(const vector& bounds) noexcept {
    return {std::floor(bounds[0]), std::floor(bounds[1]), std::ceil(bounds[2]), std::ceil(bounds[3])};
}

vector whole_pixels(const vector& bounds) noexcept {
    return {std::ceil(bounds[0]), std::ceil(bounds[1]), std::floor(bounds[2]), std::floor(bounds[3])};
}

bool reliable_device_mapping(const instance& item) noexcept {
    return reliable_device_mapping(item.mapping, item.bounds);
}

vector flat_interior(const transform& mapping, const rounded_bounds& shape) noexcept {
    const auto& [bounds, radii] = shape;
    if (!has_area(bounds))
        return {};
    const auto [tl, tr, br, bl] = radii;
    const auto across =
        mapping.enclosing({bounds[0], bounds[1] + std::max(tl, tr), bounds[2], bounds[3] - std::max(bl, br)});
    const auto down =
        mapping.enclosing({bounds[0] + std::max(tl, bl), bounds[1], bounds[2] - std::max(tr, br), bounds[3]});
    const auto area = [](const vector& rectangle) {
        return (rectangle[2] - rectangle[0]) * (rectangle[3] - rectangle[1]);
    };
    return area(across) >= area(down) ? across : down;
}

vector clip_inner_bounds(const transform& inverse, const rounded_bounds& shape) noexcept {
    const auto mapping = inverse.inverse();
    if (!mapping || !reliable_device_mapping(*mapping, shape.bounds))
        return {};
    const auto interior = flat_interior(*mapping, shape);
    return inset(interior, quad_rounding_guard);
}

vector clip_interior(const instance& item, std::span<const vector> interiors) noexcept {
    if (item.scope_meta[0] == 0 || item.scope_meta[2] != 0)
        return whole_pixels(item.geometry);
    return whole_pixels(intersect({item.geometry, interiors[item.scope_meta[0] - 1]}));
}

} // namespace khaoz::render::canvas
