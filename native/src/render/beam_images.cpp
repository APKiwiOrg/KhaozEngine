#include "beam_images.hpp"

#include "effect_geometry.hpp"
#include "frame_math.hpp"
#include "packet_rows.hpp"

#include <array>
#include <cmath>
#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::render {
namespace {

frame_vec4 rgba(std::span<const float, 4> color) noexcept { return {color[0], color[1], color[2], color[3]}; }

struct beam_view {
    frame_vec3 origin;
    frame_vec3 forward;
};

void emit_beam(std::vector<beam_vertex>& vertices, const khaoz_render_beam& row, const beam_view& view) {
    const auto a = xyz(row.a) - view.origin;
    const auto b = xyz(row.b) - view.origin;
    const auto length = length_squared(b - a);
    if (length < 1e-12F || row.width <= 0.0F)
        return;

    const auto axis = (b - a) / std::sqrt(length);
    auto across = cross(view.forward, axis);
    if (length_squared(across) < 1e-8F)
        across = effect_perpendicular(axis);
    const auto side = effect_unit(across) * (row.width * 0.5F);
    const auto core = rgba(row.core);
    const auto glow = rgba(row.glow);
    const auto shape = rgba(row.shape);
    const auto animation = rgba(row.animation);
    const beam_vertex al{a - side, {0.0F, 0.0F}, core, glow, shape, animation};
    const beam_vertex ar{a + side, {1.0F, 0.0F}, core, glow, shape, animation};
    const beam_vertex bl{b - side, {0.0F, 1.0F}, core, glow, shape, animation};
    const beam_vertex br{b + side, {1.0F, 1.0F}, core, glow, shape, animation};
    const std::array strip{al, ar, bl, ar, br, bl};
    vertices.insert(vertices.end(), strip.begin(), strip.end());
}

} // namespace

void beam_images::pack(std::span<const std::byte> rows, const khaoz_render_effect_settings& settings,
                       const khaoz_render_frame_view& view) {
    vertices.clear();
    queued = !rows.empty();
    if (!queued)
        return;

    const beam_view geometry{xyz(view.render_origin), effect_forward(xyz(settings.camera_forward))};
    const auto count = packet_row_count<khaoz_render_beam>(rows);
    vertices.reserve(count * 6);
    for (std::size_t i = 0; i < count; ++i)
        emit_beam(vertices, packet_row<khaoz_render_beam>(rows, i), geometry);
}

} // namespace khaoz::render
