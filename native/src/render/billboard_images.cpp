#include "billboard_images.hpp"

#include "frame_math.hpp"
#include "packet_rows.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::render {
namespace {

using sprite = khaoz_render_display_billboard;

struct billboard_placement {
    frame_vec3 origin;
    frame_vec3 right;
    frame_vec3 up;
};

void emit_quad(std::vector<billboard_vertex>& vertices, const sprite& row, const billboard_placement& placement) {
    const auto center = xyz(row.center) - placement.origin;
    const auto r = placement.right * row.size;
    const auto u = placement.up * row.size;
    const frame_vec4 tint{row.color[0], row.color[1], row.color[2], row.color[3]};
    const billboard_vertex bl{center - r - u, {0.0F, 0.0F}, tint};
    const billboard_vertex br{center + r - u, {1.0F, 0.0F}, tint};
    const billboard_vertex tl{center - r + u, {0.0F, 1.0F}, tint};
    const billboard_vertex tr{center + r + u, {1.0F, 1.0F}, tint};
    const std::array quad{bl, br, tl, br, tr, tl};
    vertices.insert(vertices.end(), quad.begin(), quad.end());
}

frame_vec3 unit(frame_vec3 value) noexcept { return value / std::sqrt(dot(value, value)); }

} // namespace

void billboard_images::pack(std::span<const std::byte> rows, const khaoz_render_effect_settings& settings,
                            const khaoz_render_frame_view& view) {
    vertices.clear();
    sorted_.clear();
    additive_count = 0;
    if (rows.empty())
        return;

    const auto forward = xyz(settings.camera_forward);
    auto right = xyz(settings.billboard_right);
    auto up = xyz(settings.billboard_up);
    if (settings.billboard_basis_valid == 0) {
        const auto facing = unit(dot(forward, forward) < 1e-12F ? frame_vec3{0.0F, 0.0F, -1.0F} : forward);
        const auto candidate = cross({0.0F, 1.0F, 0.0F}, facing);
        right = unit(dot(candidate, candidate) < 1e-8F ? frame_vec3{1.0F, 0.0F, 0.0F} : candidate);
        up = unit(cross(facing, right));
    }

    const auto eye = xyz(view.camera_position);
    const billboard_placement placement{xyz(view.render_origin), right, up};
    const auto count = packet_row_count<sprite>(rows);
    vertices.reserve(count * 6);
    for (std::size_t i = 0; i < count; ++i) {
        const auto row = packet_row<sprite>(rows, i);
        if (row.additive != 0)
            emit_quad(vertices, row, placement);
        else
            sorted_.push_back({-dot(xyz(row.center) - eye, forward), i});
    }
    additive_count = vertices.size();

    std::ranges::sort(sorted_, [](const sorted_sprite& left, const sorted_sprite& right) {
        if (std::isnan(left.depth) != std::isnan(right.depth))
            return std::isnan(left.depth);
        if (left.depth < right.depth)
            return true;
        if (right.depth < left.depth)
            return false;
        return left.index < right.index;
    });
    for (const auto& row : sorted_)
        emit_quad(vertices, packet_row<sprite>(rows, row.index), placement);
}

} // namespace khaoz::render
