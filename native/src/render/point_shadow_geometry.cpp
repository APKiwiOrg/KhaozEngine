#include "point_shadow_geometry.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <limits>
#include <span>
#include <tuple>

namespace khaoz::render {
namespace {

using matrix = std::array<float, 16>;
constexpr matrix identity{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1};

frame_vec3 reduce(frame_vec3 position, const khaoz_render_point_light& light, frame_vec3 origin) noexcept {
    if ((light.flags & KHAOZ_RENDER_POINT_LIGHT_ANCHORED) == 0)
        return position - origin;
    const std::array anchor{light.anchor_x, light.anchor_y, light.anchor_z};
    for (std::size_t axis = 0; axis < position.size(); ++axis)
        position[axis] = anchor_relative(anchor[axis], origin[axis], position[axis]);
    return position;
}

point_shadow_shape point_shape(const khaoz_render_point_light& light, frame_vec3 origin) noexcept {
    const point_shadow_box supplied{xyz(light.exclusion_min), xyz(light.exclusion_max)};
    point_shadow_shape shape{
        .center = reduce(xyz(std::span{light.position_radius}.first<3>()), light, origin),
        .radius = light.position_radius[3],
        .near_radius = light.near_radius,
        .exclusion = {reduce(supplied.minimum, light, origin), reduce(supplied.maximum, light, origin)},
        .boxed = false,
    };
    shape.boxed =
        (light.flags & KHAOZ_RENDER_POINT_LIGHT_ANCHORED) != 0 ? shape.exclusion.has_volume() : supplied.has_volume();
    if (!shape.boxed)
        shape.exclusion = {};
    return shape;
}

matrix face_view(uint32_t face, frame_vec3 eye) noexcept {
    constexpr std::array x{frame_vec3{0, 0, -1}, frame_vec3{0, 0, 1}, frame_vec3{1, 0, 0},
                           frame_vec3{1, 0, 0},  frame_vec3{1, 0, 0}, frame_vec3{-1, 0, 0}};
    constexpr std::array y{frame_vec3{0, 1, 0}, frame_vec3{0, 1, 0}, frame_vec3{0, 0, -1},
                           frame_vec3{0, 0, 1}, frame_vec3{0, 1, 0}, frame_vec3{0, 1, 0}};
    constexpr std::array forward{frame_vec3{1, 0, 0},  frame_vec3{-1, 0, 0}, frame_vec3{0, 1, 0},
                                 frame_vec3{0, -1, 0}, frame_vec3{0, 0, 1},  frame_vec3{0, 0, -1}};
    const auto a = x[face];
    const auto b = y[face];
    const auto axis = forward[face];
    const frame_vec3 c{-axis[0], -axis[1], -axis[2]};
    return {a[0], b[0], c[0], 0, a[1], b[1], c[1], 0, a[2], b[2], c[2], 0, -dot(a, eye), -dot(b, eye), -dot(c, eye), 1};
}

matrix projection(const point_shadow_shape& shape, float scale) noexcept {
    constexpr float near = 0.05F;
    const float far = std::max(shape.radius, 2.0F * near);
    const float range = std::isinf(far) ? -1.0F : far / (near - far);
    return {scale, 0, 0, 0, 0, scale, 0, 0, 0, 0, range, -1, 0, 0, near * range, 0};
}

matrix cell_bake(point_face_cell cell) noexcept {
    auto bake = identity;
    const auto rows = static_cast<float>(cell.rows);
    bake[0] = 1.0F / point_shadow_faces;
    bake[5] = 1.0F / rows;
    bake[12] = -1.0F + (2.0F * static_cast<float>(cell.face) + 1.0F) / point_shadow_faces;
    bake[13] = 1.0F - (2.0F * static_cast<float>(cell.row) + 1.0F) / rows;
    return bake;
}

} // namespace

bool point_shadow_box::has_volume() const noexcept {
    for (std::size_t axis = 0; axis < minimum.size(); ++axis) {
        if (!std::isfinite(minimum[axis]) || !std::isfinite(maximum[axis]) || !(maximum[axis] > minimum[axis]))
            return false;
    }
    return true;
}

point_shadow_request make_point_shadow_request(const point_shadow_source& source,
                                               const khaoz_render_frame_view& view) noexcept {
    const auto absolute = point_shape(source.light, {});
    const auto to_eye = absolute.center - xyz(view.camera_position);
    const auto key = source.light.shadow_mode == KHAOZ_RENDER_POINT_SHADOW_DYNAMIC ? static_cast<int64_t>(source.index)
                                                                                   : source.light.shadow_key;
    return {.source = &source,
            .absolute = absolute,
            .relative = point_shape(source.light, xyz(view.render_origin)),
            .key = key,
            .distance_squared = dot(to_eye, to_eye)};
}

int compare_shadow_distance(float a, float b) noexcept {
    if (a < b)
        return -1;
    if (a > b)
        return 1;
    return static_cast<int>(std::isnan(b)) - static_cast<int>(std::isnan(a));
}

bool point_request_less(const point_shadow_request& a, const point_shadow_request& b) noexcept {
    if (a.is_static() != b.is_static())
        return a.is_static();
    if (!a.is_static()) {
        if (const int distance = compare_shadow_distance(a.distance_squared, b.distance_squared); distance != 0)
            return distance < 0;
    }
    return std::tie(a.key, a.source->index) < std::tie(b.key, b.source->index);
}

bool valid_point_shadow_settings(const khaoz_render_point_shadow_settings& settings) noexcept {
    return settings.enabled == 0 ||
           (settings.enabled == 1 && settings.face_resolution >= 64 && settings.face_resolution <= 1024 &&
            settings.row_floor >= 1 && settings.row_floor <= point_shadow_row_limit &&
            std::isfinite(settings.projection_scale) && settings.projection_scale > 0.0F);
}

point_face_image pack_point_shadow_face(const point_shadow_shape& shape, point_face_cell cell, frame_vec3 origin,
                                        float projection_scale, bool fused) noexcept {
    point_face_image image{};
    const auto view_projection =
        frame_multiply(face_view(cell.face, shape.center), projection(shape, projection_scale), fused);
    const auto baked = frame_multiply(view_projection, cell_bake(cell), fused);
    std::ranges::copy(baked, image.begin());
    std::ranges::copy(shape.center, image.begin() + 16);
    image[19] = shape.radius;
    const float texel = 2.0F * std::max(shape.radius, 0.001F) / static_cast<float>(cell.resolution);
    image[20] = std::min(6.0F, 1.0F / std::max(4.0F * texel, 1e-6F));
    std::ranges::copy(origin, image.begin() + 21);
    image[24] = std::max(0.0F, shape.near_radius);
    constexpr float empty_corner = std::numeric_limits<float>::max();
    std::ranges::copy(shape.boxed ? shape.exclusion.minimum : frame_vec3{empty_corner, empty_corner, empty_corner},
                      image.begin() + 28);
    std::ranges::copy(shape.boxed ? shape.exclusion.maximum : frame_vec3{-empty_corner, -empty_corner, -empty_corner},
                      image.begin() + 32);
    return image;
}

} // namespace khaoz::render
