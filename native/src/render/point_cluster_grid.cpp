#include "point_cluster_grid.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <span>

namespace khaoz::render {
namespace {

bool finite(const auto& values) noexcept {
    return std::ranges::all_of(values, [](float value) { return std::isfinite(value); });
}

bool unproject(frame_vec4 point, const khaoz_render_point_cluster_view& view, frame_vec3& output) noexcept {
    const auto homogeneous = transform(point, view.inverse_raster_view_projection, view.fused_transforms != 0);
    if (!finite(homogeneous) || std::abs(homogeneous[3]) <= 1e-8F)
        return false;
    output = xyz(std::span{homogeneous}.first<3>()) / homogeneous[3];
    return finite(output);
}

bool prepare_ray(point_cluster_grid::ray& ray, frame_vec3 eye, frame_vec3 forward, float x, float y,
                 const khaoz_render_point_cluster_view& view) noexcept {
    if (!unproject({x, y, 0.0F, 1.0F}, view, ray.clip_near) || !unproject({x, y, 1.0F, 1.0F}, view, ray.clip_far))
        return false;
    ray.near_depth = dot(ray.clip_near - eye, forward);
    ray.far_depth = dot(ray.clip_far - eye, forward);
    const float scale = std::max({1.0F, std::abs(ray.near_depth), std::abs(ray.far_depth)});
    return std::isfinite(ray.near_depth) && std::isfinite(ray.far_depth) &&
           ray.far_depth - ray.near_depth > point_cluster_grid::geometry_epsilon * scale;
}

float minimum_depth(float a, float b) noexcept { return (b < a || (b == a && std::signbit(b))) ? b : a; }
float maximum_depth(float a, float b) noexcept { return (b > a || (b == a && !std::signbit(b))) ? b : a; }

} // namespace

float max_abs(frame_vec3 value) noexcept {
    return std::ranges::any_of(value, [](float lane) { return std::isnan(lane); })
               ? std::numeric_limits<float>::quiet_NaN()
               : std::max({std::abs(value[0]), std::abs(value[1]), std::abs(value[2])});
}

bool point_cluster_grid::prepare(const khaoz_render_frame_view& view,
                                 const khaoz_render_point_cluster_view& cluster_view) noexcept {
    eye = xyz(view.camera_position) - xyz(view.render_origin);
    forward = xyz(cluster_view.camera_forward);
    if (cluster_view.has_inverse == 0 || !finite(cluster_view.inverse_raster_view_projection) ||
        !finite(view.projection) || !finite(eye) || !finite(forward) || !finite(view.render_origin))
        return false;

    constexpr float projection_epsilon = 1e-5F;
    const bool perspective = std::abs(view.projection[15]) <= projection_epsilon;
    if (perspective == (std::abs(view.projection[11]) <= projection_epsilon))
        return false;

    const float length_squared = dot(forward, forward);
    if (!std::isfinite(length_squared) || length_squared <= 1e-12F)
        return false;
    forward = forward / std::sqrt(length_squared);
    fused_ = cluster_view.fused_transforms != 0;

    float near = std::numeric_limits<float>::infinity();
    float far = -near;
    for (int y = 0; y <= rows; ++y) {
        const float ndc_y = -1.0F + 2.0F * static_cast<float>(y) / static_cast<float>(rows);
        for (int x = 0; x <= columns; ++x) {
            const float ndc_x = -1.0F + 2.0F * static_cast<float>(x) / static_cast<float>(columns);
            auto& boundary_ray = rays[boundary_index(x, y)];
            if (!prepare_ray(boundary_ray, eye, forward, ndc_x, ndc_y, cluster_view))
                return false;
            near = minimum_depth(near, boundary_ray.near_depth);
            far = maximum_depth(far, boundary_ray.far_depth);
        }
    }
    if (far <= near || (perspective && near <= 0.0F))
        return false;
    const float log_range = perspective ? cluster_view.perspective_log_range : 0.0F;
    if (perspective && (!std::isfinite(log_range) || log_range <= 0.0F))
        return false;

    depth = {near, far, log_range, perspective ? 1.0F : 0.0F};
    slice_depth.front() = near;
    slice_depth.back() = far;
    if (perspective) {
        static_assert(KHAOZ_RENDER_POINT_CLUSTER_INTERIOR_SPLITS == slices - 1);
        const auto& depths = cluster_view.perspective_split_depths;
        if (!finite(depths) || !std::ranges::is_sorted(depths) || depths[0] < near || depths[slices - 2] > far)
            return false;
        std::ranges::copy(depths, slice_depth.begin() + 1);
    } else {
        for (std::size_t slice = 1; slice < slices; ++slice) {
            const float fraction = static_cast<float>(slice) / static_cast<float>(slices);
            slice_depth[slice] = near + (far - near) * fraction;
        }
    }
    geometry_scale = 0.0F;
    for (const auto& boundary_ray : rays) {
        const auto scale_near = max_abs(point_at_depth(boundary_ray, near));
        const auto scale_far = max_abs(point_at_depth(boundary_ray, far));
        if (std::isnan(scale_near) || std::isnan(scale_far)) {
            geometry_scale = std::numeric_limits<float>::quiet_NaN();
            break;
        }
        geometry_scale = std::max({geometry_scale, scale_near, scale_far});
    }
    return true;
}

frame_vec3 point_cluster_corners::center() const noexcept {
    auto sum = points[0];
    for (const auto& point : std::span{points}.subspan<1>())
        sum = sum + point;
    return sum * 0.125F;
}

std::array<std::array<frame_vec3, 3>, 6> point_cluster_corners::faces() const noexcept {
    const auto& [n00, n10, n01, n11, f00, f10, f01, f11] = points;
    return {{{n00, f00, f01}, {n10, n11, f11}, {n00, n10, f10}, {n01, f01, f11}, {n00, n01, n11}, {f00, f10, f11}}};
}

point_cluster_corners point_cluster_grid::corners(point_cluster_cell cell) const noexcept {
    const auto slice = static_cast<std::size_t>(cell.z);
    const std::array beside{&rays[boundary_index(cell.x, cell.y)], &rays[boundary_index(cell.x + 1, cell.y)],
                            &rays[boundary_index(cell.x, cell.y + 1)], &rays[boundary_index(cell.x + 1, cell.y + 1)]};
    point_cluster_corners result;
    for (std::size_t corner = 0; corner < beside.size(); ++corner) {
        result.points[corner] = point_at_depth(*beside[corner], slice_depth[slice]);
        result.points[corner + beside.size()] = point_at_depth(*beside[corner], slice_depth[slice + 1]);
    }
    return result;
}

frame_vec3 point_cluster_grid::point_at_depth(const ray& boundary_ray, float at_depth) const noexcept {
    const float amount = (at_depth - boundary_ray.near_depth) / (boundary_ray.far_depth - boundary_ray.near_depth);
    const auto far = boundary_ray.clip_far * amount;
    const float near_weight = 1.0F - amount;
    return {frame_multiply_add(boundary_ray.clip_near[0], near_weight, far[0], fused_),
            frame_multiply_add(boundary_ray.clip_near[1], near_weight, far[1], fused_),
            frame_multiply_add(boundary_ray.clip_near[2], near_weight, far[2], fused_)};
}

} // namespace khaoz::render
