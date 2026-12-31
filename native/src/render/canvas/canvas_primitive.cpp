#include "canvas_primitive.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

namespace khaoz::render::canvas {
namespace {

vector copy(const float* values) noexcept { return {values[0], values[1], values[2], values[3]}; }

bool nonnegative(float value) noexcept { return value >= 0; }

vector edge_bounds(const vector& size, bool snap) noexcept {
    const auto far_edge = [snap](float origin, float extent) {
        const auto edge = origin + extent;
        return snap && extent > 0 && edge == origin ? std::nextafter(origin, std::numeric_limits<float>::infinity())
                                                    : edge;
    };
    return {size[0], size[1], far_edge(size[0], size[2]), far_edge(size[1], size[3])};
}

vector clamped_radii(const vector& radii, float limit) noexcept {
    return {std::min(radii[0], limit), std::min(radii[1], limit), std::min(radii[2], limit), std::min(radii[3], limit)};
}

bool make_arc(uint32_t index, instance& output) {
    auto& [inner, outer, start, sweep] = output.parameters;
    if (inner < 0 || outer < inner)
        throw input_failure{KHAOZ_CANVAS_REASON_NEGATIVE_SIZE, index};
    const auto x = output.bounds[0];
    const auto y = output.bounds[1];
    output.geometry = {x - outer, y - outer, x + outer, y + outer};
    return outer > inner && sweep != 0;
}

bool make_triangle(instance& output) {
    const auto [ax, ay, bx, by] = output.bounds;
    const auto cx = output.radii[0];
    const auto cy = output.radii[1];
    output.geometry = {std::min({ax, bx, cx}), std::min({ay, by, cy}), std::max({ax, bx, cx}), std::max({ay, by, cy})};
    return (bx - ax) * (cy - ay) - (by - ay) * (cx - ax) != 0;
}

void shape_shadow(instance& output) noexcept {
    auto [offset_x, offset_y, spread, sigma] = output.parameters;
    const bool inside = (output.meta[1] & KHAOZ_CANVAS_SHADOW_INSIDE) != 0;
    const float grow = inside ? -spread : spread;
    const auto& base = output.bounds;
    output.extra[0] = {base[0] + offset_x - grow, base[1] + offset_y - grow, base[2] + offset_x + grow,
                       base[3] + offset_y + grow};
    const auto& source = output.extra[0];
    const float limit = std::max(0.0F, 0.5F * std::min(source[2] - source[0], source[3] - source[1]));
    for (size_t corner = 0; corner < 4; ++corner)
        output.extra[1][corner] = std::clamp(output.radii[corner] + grow, 0.0F, limit);
    if (!inside) {
        const float tail = sigma * 4;
        output.geometry = {source[0] - tail, source[1] - tail, source[2] + tail, source[3] + tail};
    }
}

void check_shadow(const instance& output, uint32_t index) {
    if (output.parameters[3] < 0)
        throw input_failure{KHAOZ_CANVAS_REASON_NEGATIVE_SIZE, index};
    constexpr uint32_t incompatible = KHAOZ_CANVAS_SHADOW_INSIDE | KHAOZ_CANVAS_SHADOW_KNOCKOUT;
    if ((output.meta[1] & incompatible) == incompatible)
        throw input_failure{KHAOZ_CANVAS_REASON_FLAGS, index};
}

void check_frame(const instance& output, uint32_t index) {
    const auto& source = output.extra[0];
    const auto& dest = output.extra[1];
    const auto& tile = output.extra[2];
    if (!std::ranges::all_of(source, nonnegative) || !std::ranges::all_of(dest, nonnegative) ||
        source[0] + source[2] > 1 || source[1] + source[3] > 1)
        throw input_failure{KHAOZ_CANVAS_REASON_MARGIN, index};
    if (tile[0] < 0 || tile[1] < 0)
        throw input_failure{KHAOZ_CANVAS_REASON_NEGATIVE_SIZE, index};
}

} // namespace

bool bounded(float coordinate) noexcept {
    return std::isfinite(coordinate) && std::abs(coordinate) <= coordinate_limit;
}

void require_coordinates(std::span<const float> values, uint32_t index) {
    for (const auto value : values) {
        if (!std::isfinite(value))
            throw input_failure{KHAOZ_CANVAS_REASON_NONFINITE, index};
        if (std::abs(value) > coordinate_limit)
            throw input_failure{KHAOZ_CANVAS_REASON_RANGE, index};
    }
}

void require_sampler(const khaoz_canvas_picture& picture, uint32_t index) {
    if (picture.sampler != KHAOZ_CANVAS_POINT && picture.sampler != KHAOZ_CANVAS_LINEAR)
        throw input_failure{KHAOZ_CANVAS_REASON_SAMPLER, index};
}

void fit_frame_margins(instance& output, point size) noexcept {
    auto& edges = output.extra[1];
    const auto fit = [](float& first, float& last, float width) {
        const auto sum = first + last;
        if (sum > width) {
            first *= width / sum;
            last = width - first;
        }
    };
    fit(edges[0], edges[2], size[0]);
    fit(edges[1], edges[3], size[1]);
}

void snap_primitive(instance& output) noexcept {
    output.bounds = snap_bounds(output.mapping, output.bounds);
    output.geometry = output.bounds;
    const point size{output.bounds[2] - output.bounds[0], output.bounds[3] - output.bounds[1]};
    output.radii = clamped_radii(output.radii, 0.5F * std::min(size[0], size[1]));
    if (output.meta[0] == KHAOZ_CANVAS_BOX && output.parameters[0] > 0) {
        const auto pixel = device_inset(output.inverse, 1);
        const auto border = output.parameters[0];
        output.parameters[0] = std::max(1.0F, std::nearbyint(border / pixel[0])) * pixel[0];
        output.parameters[1] = std::max(1.0F, std::nearbyint(border / pixel[1])) * pixel[1];
    }
    if (output.meta[0] == KHAOZ_CANVAS_FRAME)
        fit_frame_margins(output, size);
    if (output.meta[0] == KHAOZ_CANVAS_SHADOW)
        shape_shadow(output);
}

bool make_primitive(const khaoz_canvas_row& row, uint32_t index, instance& output) {
    require_coordinates(row.bounds, index);
    require_coordinates(row.color, index);
    require_coordinates(row.radii, index);
    require_coordinates(row.parameters, index);
    require_coordinates(row.extra, index);

    output = {.bounds = copy(row.bounds),
              .geometry = {},
              .radii = copy(row.radii),
              .color = copy(row.color),
              .parameters = copy(row.parameters),
              .extra = {copy(row.extra), copy(row.extra + 4), copy(row.extra + 8)},
              .meta = {row.kind, row.flags, row.fill, row.data}};
    if (row.kind == KHAOZ_CANVAS_ARC)
        return make_arc(index, output);
    if (row.kind == KHAOZ_CANVAS_TRIANGLES)
        return make_triangle(output);
    if ((row.flags & KHAOZ_CANVAS_PICTURE_PAINT) != 0 &&
        (row.extra[10] < 0 || row.extra[10] > 1 || std::abs(row.extra[11]) > 1))
        throw input_failure{KHAOZ_CANVAS_REASON_RANGE, index};

    const float width = row.bounds[2];
    const float height = row.bounds[3];
    if (width < 0 || height < 0 || !std::ranges::all_of(row.radii, nonnegative))
        throw input_failure{KHAOZ_CANVAS_REASON_NEGATIVE_SIZE, index};
    if (row.kind == KHAOZ_CANVAS_BOX && row.parameters[0] < 0)
        throw input_failure{KHAOZ_CANVAS_REASON_NEGATIVE_SIZE, index};
    if ((row.flags & KHAOZ_CANVAS_BOX_MIX) != 0) {
        const float share = row.parameters[1];
        if (share < 0 || share > 1)
            throw input_failure{KHAOZ_CANVAS_REASON_RANGE, index};
        output.parameters[1] = 0;
        output.parameters[2] = share;
    }
    if (row.kind == KHAOZ_CANVAS_FRAME) {
        check_frame(output, index);
        fit_frame_margins(output, {width, height});
    }
    output.radii = clamped_radii(output.radii, 0.5F * std::min(width, height));
    output.bounds = edge_bounds(output.bounds, (row.flags & KHAOZ_CANVAS_SNAP) != 0);
    output.geometry = output.bounds;
    if (row.kind == KHAOZ_CANVAS_SHADOW) {
        check_shadow(output, index);
        shape_shadow(output);
    }
    return width > 0 && height > 0;
}

void require_fill(const khaoz_canvas_fill& fill, uint32_t index) {
    if (fill.kind == KHAOZ_CANVAS_FILL_PICTURE_MIX) {
        require_coordinates(fill.geometry, index);
        require_coordinates(std::span{fill.tile, 1}, index);
        if (fill.stop_count != 0 || fill.picture != 0 || fill.tile[0] < 0 || fill.tile[0] > 1)
            throw input_failure{KHAOZ_CANVAS_REASON_FILL, index};
        return;
    }
    if (fill.kind > KHAOZ_CANVAS_FILL_RADIAL || fill.stop_count == 0 || fill.stop_count > 8 ||
        (fill.kind == KHAOZ_CANVAS_FILL_SOLID && fill.stop_count != 1))
        throw input_failure{KHAOZ_CANVAS_REASON_FILL, index};
    require_coordinates(fill.geometry, index);
    require_coordinates(fill.tile, index);
    require_coordinates(std::span{fill.colors, size_t{4} * fill.stop_count}, index);
    const auto offsets = std::span{fill.offsets, fill.stop_count};
    require_coordinates(offsets, index);
    const auto axis_x = fill.geometry[2];
    const auto axis_y = fill.geometry[3];
    if ((fill.kind == KHAOZ_CANVAS_FILL_LINEAR && axis_x == 0 && axis_y == 0) ||
        (fill.kind == KHAOZ_CANVAS_FILL_RADIAL && (axis_x <= 0 || axis_y <= 0)) ||
        (fill.picture && (fill.tile[2] <= 0 || fill.tile[3] <= 0)))
        throw input_failure{KHAOZ_CANVAS_REASON_FILL, index};

    float prior = -1;
    for (const float stop : offsets) {
        if (stop <= prior || stop < 0 || stop > 1)
            throw input_failure{KHAOZ_CANVAS_REASON_FILL, index};
        prior = stop;
    }
}

} // namespace khaoz::render::canvas
