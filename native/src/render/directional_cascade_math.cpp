#include "directional_cascade_math.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <limits>
#include <span>

namespace khaoz::render {
namespace {

using vector4 = std::array<float, 4>;

float dot(cascade_vec a, cascade_vec b) noexcept { return (a[0] * b[0] + a[1] * b[1]) + (a[2] * b[2] + 0.0F); }

cascade_vec cross(cascade_vec a, cascade_vec b) noexcept {
    return {a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]};
}

cascade_vec read_vec(std::span<const float> lanes) noexcept { return {lanes[0], lanes[1], lanes[2]}; }

cascade_vec divide(cascade_vec vector, float divisor) noexcept {
    return {vector[0] / divisor, vector[1] / divisor, vector[2] / divisor};
}

cascade_vec normalize(cascade_vec vector) noexcept { return divide(vector, cascade_length(vector)); }

vector4 transform(vector4 point, const cascade_matrix& matrix, bool fused) noexcept {
    // System.Numerics MultiplyAddEstimate uses the caller runtime's FMA support.
    vector4 result{};
    for (std::size_t lane = 0; lane < result.size(); ++lane) {
        float value = matrix[lane] * point[0];
        for (std::size_t row = 1; row < point.size(); ++row)
            value = fused ? std::fma(matrix[row * 4 + lane], point[row], value)
                          : matrix[row * 4 + lane] * point[row] + value;
        result[lane] = value;
    }
    return result;
}

cascade_matrix multiply(const cascade_matrix& left, const cascade_matrix& right, bool fused) noexcept {
    cascade_matrix result{};
    for (std::size_t row = 0; row < 4; ++row) {
        const auto i = row * 4;
        const auto product = transform({left[i], left[i + 1], left[i + 2], left[i + 3]}, right, fused);
        std::ranges::copy(product, result.begin() + static_cast<std::ptrdiff_t>(i));
    }
    return result;
}

struct cascade_view {
    cascade_vec eye;
    cascade_vec target;
};

cascade_matrix look_at(cascade_view view, cascade_vec up) noexcept {
    const auto z = normalize((view.target - view.eye) * -1.0F);
    const auto x = normalize(cross(up, z));
    const auto y = cross(z, x);
    const auto negative_eye = view.eye * -1.0F;
    return {x[0],
            y[0],
            z[0],
            0.0F,
            x[1],
            y[1],
            z[1],
            0.0F,
            x[2],
            y[2],
            z[2],
            0.0F,
            dot(x, negative_eye),
            dot(y, negative_eye),
            dot(z, negative_eye),
            1.0F};
}

struct slice_sphere {
    cascade_vec center;
    float radius;
};

float snap_texel(float coordinate, float texel) noexcept {
    const float cells = coordinate / texel;
    if (!std::isfinite(cells))
        return cells * texel;
    return std::copysign(cells - std::remainder(cells, 1.0F), cells) * texel;
}

cascade_matrix light_matrix(const cascade_light_basis& light, slice_sphere sphere, uint32_t resolution,
                            bool fused) noexcept {
    const float fitted_radius = std::max(sphere.radius, 0.001F);
    const auto direction = light.direction;
    const auto up = std::abs(direction[1]) > 0.98F ? cascade_vec{0.0F, 0.0F, 1.0F} : cascade_vec{0.0F, 1.0F, 0.0F};
    auto light_center = cascade_transform(sphere.center, light.rotation, fused);
    const float texel = cascade_texel_size(fitted_radius, resolution);
    light_center[0] = snap_texel(light_center[0], texel);
    light_center[1] = snap_texel(light_center[1], texel);
    const auto snapped = cascade_transform(light_center, light.inverse, fused);
    const float diameter = 2.0F * fitted_radius;
    const auto light_view = look_at({.eye = snapped - direction * diameter, .target = snapped}, up);
    auto projection = cascade_matrix_identity;
    projection[0] = 2.0F / diameter;
    projection[5] = 2.0F / diameter;
    projection[10] = 1.0F / -(diameter + diameter);
    projection[14] = 0.0F * projection[10];
    return multiply(light_view, projection, fused);
}

cascade_vec centroid(std::span<const cascade_vec, 4> corners) noexcept {
    return (corners[0] + corners[1] + corners[2] + corners[3]) * 0.25F;
}

slice_sphere slice_bounds(const std::array<cascade_vec, 8>& corners, float near, float far) noexcept {
    std::array<cascade_vec, 8> slice{};
    for (std::size_t i = 0; i < 4; ++i) {
        const auto edge = corners[i + 4] - corners[i];
        slice[i] = corners[i] + edge * near;
        slice[i + 4] = corners[i] + edge * far;
    }
    const auto a = centroid(std::span{slice}.first<4>());
    const auto b = centroid(std::span{slice}.last<4>());
    float near_squared = 0;
    float far_squared = 0;
    for (std::size_t i = 0; i < 4; ++i) {
        const auto near_offset = slice[i] - a;
        const auto far_offset = slice[i + 4] - b;
        near_squared = std::max(near_squared, dot(near_offset, near_offset));
        far_squared = std::max(far_squared, dot(far_offset, far_offset));
    }
    const auto axis = b - a;
    const float length_squared = dot(axis, axis);
    const float along =
        length_squared > 1e-12F
            ? std::clamp((length_squared + far_squared - near_squared) / (2.0F * length_squared), 0.0F, 1.0F)
            : 0.5F;
    const auto center = a + axis * along;
    float radius_squared = 0;
    for (const auto& corner : slice) {
        const auto offset = corner - center;
        radius_squared = std::max(radius_squared, dot(offset, offset));
    }
    return {center, std::sqrt(radius_squared)};
}

} // namespace

cascade_vec operator+(cascade_vec a, cascade_vec b) noexcept { return {a[0] + b[0], a[1] + b[1], a[2] + b[2]}; }

cascade_vec operator-(cascade_vec a, cascade_vec b) noexcept { return {a[0] - b[0], a[1] - b[1], a[2] - b[2]}; }

cascade_vec operator*(cascade_vec vector, float scale) noexcept {
    return {vector[0] * scale, vector[1] * scale, vector[2] * scale};
}

float cascade_length(cascade_vec vector) noexcept { return std::sqrt(dot(vector, vector)); }

cascade_vec cascade_transform(cascade_vec point, const cascade_matrix& matrix, bool fused) noexcept {
    return read_vec(transform({point[0], point[1], point[2], 1.0F}, matrix, fused));
}

cascade_matrix cascade_column(const cascade_matrix& matrix, cascade_atlas_column atlas, bool fused) noexcept {
    auto column = cascade_matrix_identity;
    const auto columns = static_cast<float>(atlas.count);
    column[0] = 1.0F / columns;
    column[12] = -1.0F + (2.0F * static_cast<float>(atlas.index) + 1.0F) / columns;
    return multiply(matrix, column, fused);
}

float cascade_texel_size(float radius, uint32_t resolution) noexcept {
    return (2.0F * std::max(radius, 0.001F)) / static_cast<float>(std::max(resolution, 1U));
}

std::array<float, KHAOZ_RENDER_MAX_CASCADES> cascade_splits(uint32_t count, cascade_distances distances) noexcept {
    std::array<float, KHAOZ_RENDER_MAX_CASCADES> splits{};
    const float near = std::max(distances.near_distance, 0.001F);
    const float far = std::max(distances.far_distance, near);
    splits[0] = near;
    if (count == 1)
        return splits;

    for (uint32_t i = 0; i < count; ++i) {
        const float fraction = static_cast<float>(i) / static_cast<float>(count - 1);
        const float linear = near + (far - near) * fraction;
        const float logarithmic = near * std::pow(far / near, fraction);
        splits[i] = 0.6F * logarithmic + (1.0F - 0.6F) * linear;
    }
    return splits;
}

static std::optional<std::array<cascade_vec, 8>>
cascade_frustum_corners(const khaoz_render_shadow_settings& settings) noexcept {
    if (settings.has_inverse_view_projection == 0)
        return std::nullopt;
    cascade_matrix inv{};
    std::ranges::copy(settings.inverse_view_projection, inv.begin());
    const bool fused = settings.fused_transforms != 0;
    std::array<cascade_vec, 8> corners{};
    for (std::size_t i = 0; i < corners.size(); ++i) {
        const auto point =
            transform({(i & 1U) != 0 ? 1.0F : -1.0F, (i & 2U) != 0 ? 1.0F : -1.0F, (i & 4U) != 0 ? 1.0F : 0.0F, 1.0F},
                      inv, fused);
        if (std::abs(point[3]) < 1e-9F)
            return std::nullopt;
        corners[i] = divide(read_vec(point), point[3]);
    }
    return corners;
}

bool adopt_cascade_light(cascade_vec held, cascade_vec live, float radius, uint32_t resolution, float caster_height,
                         float budget) noexcept {
    if (!std::ranges::all_of(live, [](float lane) { return std::isfinite(lane); }) ||
        !(budget > 0.0F && caster_height > 0.0F && radius > 0.0F) || resolution == 0)
        return true;
    const float elevation = std::min(std::abs(held[1]), std::abs(live[1]));
    const float threshold = budget * cascade_texel_size(radius, resolution) * elevation * elevation / caster_height;
    if (!std::isfinite(threshold) || threshold < 1e-5F)
        return true;
    const float chord = cascade_length(held - live);
    return 2.0F * std::asin(std::min(1.0F, chord * 0.5F)) >= threshold;
}

cascade_fits fit_directional_cascades(const khaoz_render_shadow_settings& settings, const khaoz_render_frame_view& view,
                                      const khaoz_render_shadow_capture& capture, cascade_vec live_light,
                                      std::optional<cascade_light_basis>& held_light) {
    cascade_fits fits{};
    const bool fused = settings.fused_transforms != 0;
    const auto origin = read_vec(view.render_origin);
    cascade_light_basis light{.live = live_light, .direction = read_vec(settings.light_direction)};
    std::ranges::copy(settings.light_rotation, light.rotation.begin());
    std::ranges::copy(settings.inverse_light_rotation, light.inverse.begin());
    if (capture.count != 0) {
        fits.count = std::min(capture.count, settings.cascade_count);
        const auto cells = std::span{capture.centers_and_radii};
        for (uint32_t i = 0; i < fits.count; ++i) {
            const auto cell = cells.subspan(std::size_t{i} * 4, 4);
            fits.radii[i] = cell[3];
            fits.matrices[i] = light_matrix(light, {read_vec(cell) - origin, cell[3]}, settings.resolution, fused);
        }
        return fits;
    }

    const auto corners = cascade_frustum_corners(settings);
    if (!corners)
        return fits;

    const auto eye = read_vec(view.camera_position) - origin;
    const auto forward = read_vec(settings.camera_forward);
    const float near = dot(centroid(std::span{*corners}.first<4>()) - eye, forward);
    const float far = dot(centroid(std::span{*corners}.last<4>()) - eye, forward);
    if (far < near)
        return fits;
    const float range = std::max(far - near, 0.001F);
    const auto splits = cascade_splits(
        settings.cascade_count, {.near_distance = settings.near_distance, .far_distance = settings.max_distance});
    std::array<slice_sphere, KHAOZ_RENDER_MAX_CASCADES> spheres{};
    float previous = near;
    float min_radius = std::numeric_limits<float>::max();
    for (uint32_t i = 0; i < settings.cascade_count; ++i) {
        const float end = std::clamp(splits[i], near, far);
        spheres[i] = slice_bounds(*corners, (previous - near) / range, (end - near) / range);
        min_radius = std::min(min_radius, spheres[i].radius);
        previous = std::max(previous, end);
    }
    if (!held_light || adopt_cascade_light(held_light->live, live_light, min_radius, settings.resolution,
                                           settings.hold_caster_height, settings.hold_texels))
        held_light = light;

    fits.count = settings.cascade_count;
    for (uint32_t i = 0; i < fits.count; ++i) {
        fits.radii[i] = spheres[i].radius;
        fits.matrices[i] = light_matrix(*held_light, spheres[i], settings.resolution, fused);
    }
    return fits;
}

cascade_cull::cascade_cull(const cascade_matrix& matrix, uint32_t resolution) noexcept
    : limit_(1.0F + 8.0F / static_cast<float>(std::max(resolution, 1U))) {
    for (std::size_t axis = 0; axis < 3; ++axis) {
        gradients_[axis] = {matrix[axis], matrix[4 + axis], matrix[8 + axis]};
        offset_[axis] = matrix[12 + axis];
        scale_[axis] = cascade_length(gradients_[axis]);
    }
}

bool cascade_cull::intersects(cascade_vec center, float radius) const noexcept {
    const float r = std::max(radius, 0.0F);
    for (std::size_t axis = 0; axis < 3; ++axis) {
        const float projected = dot(center, gradients_[axis]) + offset_[axis];
        const float extent = r * scale_[axis];
        if (projected - extent > limit_ || (axis != 2 && projected + extent < -limit_))
            return false;
    }
    return true;
}

} // namespace khaoz::render
