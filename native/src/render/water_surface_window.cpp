#include "water_surface_window.hpp"

#include "frame_packet.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <optional>

namespace khaoz::render {
namespace {

constexpr double cell = water_surface_window::cell_metres;
constexpr double extent = water_surface_window::extent_metres;
constexpr double fade_metres = 4.0;
constexpr double near_reach_metres = 28.0;

using ground_point = std::array<double, 2>;

double snap_down(double value) noexcept { return std::floor(value / cell) * cell; }

// Snapping must not move the near edge of the view into the outer fade band.
double keep_near_inside(double low, double near) noexcept {
    return std::clamp(low, std::ceil((near - (extent - fade_metres)) / cell) * cell, snap_down(near - fade_metres));
}

std::optional<ground_point> hit(const frame_vec3& eye, const frame_vec3& direction, float surface_y) noexcept {
    if (direction[1] == 0.0F)
        return std::nullopt;
    const double distance = (double{surface_y} - eye[1]) / direction[1];
    if (!std::isfinite(distance) || distance < 0.0)
        return std::nullopt;
    const ground_point point{eye[0] + direction[0] * distance, eye[2] + direction[2] * distance};
    if (!std::isfinite(point[0]) || !std::isfinite(point[1]))
        return std::nullopt;
    return point;
}

// The direction from the near to the far plane at the middle of the bottom edge of the screen.
std::optional<frame_vec3> bottom_edge(const frame_packet& packet) noexcept {
    const auto& view = packet.water_caustic_view;
    if (view.has_inverse == 0)
        return std::nullopt;
    const bool fused = packet.point_cluster_view.fused_transforms != 0;
    const auto near = transform({0.0F, -1.0F, 0.0F, 1.0F}, view.inverse_view_projection, fused);
    const auto far = transform({0.0F, -1.0F, 1.0F, 1.0F}, view.inverse_view_projection, fused);
    if (near[3] == 0.0F || far[3] == 0.0F)
        return std::nullopt;
    return xyz(std::span{far}.first<3>()) / far[3] - xyz(std::span{near}.first<3>()) / near[3];
}

bool is_orthographic(const khaoz_render_frame_view& view) noexcept {
    constexpr float epsilon = 1e-5F;
    return std::abs(view.projection[11]) <= epsilon && std::abs(view.projection[15]) > epsilon;
}

} // namespace

water_surface_window place_surface_window(const frame_packet& packet, float surface_y) {
    const auto origin = xyz(packet.view.render_origin);
    const auto eye = xyz(packet.view.camera_position) - origin;
    const auto forward = xyz(packet.point_cluster_view.camera_forward);
    const bool orthographic = is_orthographic(packet.view);
    const ground_point below_eye{eye[0], eye[2]};
    const auto looked_at = hit(eye, forward, surface_y);

    auto near = below_eye;
    auto middle = looked_at.value_or(below_eye);
    if (!orthographic) {
        if (const auto edge = bottom_edge(packet))
            near = hit(eye, *edge, surface_y).value_or(below_eye);
        const ground_point heading{forward[0], forward[2]};
        const double length = std::sqrt(heading[0] * heading[0] + heading[1] * heading[1]);
        const double distance = looked_at ? std::sqrt((middle[0] - near[0]) * (middle[0] - near[0]) +
                                                      (middle[1] - near[1]) * (middle[1] - near[1]))
                                          : near_reach_metres;
        const double reach = managed_min(distance, near_reach_metres);
        for (std::size_t axis = 0; axis < middle.size(); ++axis)
            middle.at(axis) = near.at(axis) + (length > 0.0 ? heading.at(axis) / length * reach : 0.0);
    }

    const ground_point anchor{origin[0], origin[2]};
    water_surface_window window;
    for (std::size_t axis = 0; axis < anchor.size(); ++axis) {
        double low = snap_down(middle.at(axis) + anchor.at(axis) - extent / 2.0);
        if (!orthographic)
            low = keep_near_inside(low, near.at(axis) + anchor.at(axis));
        window.low.at(axis) = static_cast<float>(low - anchor.at(axis));
    }
    return window;
}

} // namespace khaoz::render
