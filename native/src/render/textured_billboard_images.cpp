#include "textured_billboard_images.hpp"

#include "packet_rows.hpp"

#include <cstddef>
#include <cstdint>

namespace khaoz::render {

void textured_billboard_images::pack(std::span<const std::byte> rows, const khaoz_render_effect_settings& settings,
                                     const khaoz_render_frame_view& view) {
    using sprite = khaoz_render_textured_billboard;
    vertices.clear();
    runs.clear();
    order_.clear();
    const auto count = packet_row_count<sprite>(rows);
    if (count == 0)
        return;

    const auto forward = xyz(settings.camera_forward);
    const auto basis = effect_billboard_basis(forward);
    const auto eye = xyz(view.camera_position);
    const auto origin = xyz(view.render_origin);
    order_.reserve(count);
    vertices.reserve(count * 6);
    for (std::size_t i = 0; i < count; ++i)
        order_.push_back({effect_depth(xyz(packet_row<sprite>(rows, i).center), eye, forward), i});
    sort_effect_depth(order_);

    for (const auto& entry : order_) {
        const auto row = packet_row<sprite>(rows, entry.index);
        if (runs.empty() || runs.back().texture_key != row.texture_key || runs.back().additive != row.additive)
            runs.push_back({row.texture_key, row.additive, static_cast<uint32_t>(vertices.size()), 0});
        const frame_vec4 uv{row.source_uv[0], row.source_uv[1], row.source_uv[2], row.source_uv[3]};
        const frame_vec4 color{row.color[0], row.color[1], row.color[2], row.color[3]};
        const auto quad = billboard_quad(xyz(row.center) - origin, row.size, basis, uv, color);
        vertices.insert(vertices.end(), quad.begin(), quad.end());
        runs.back().vertex_count += static_cast<uint32_t>(quad.size());
    }
}

} // namespace khaoz::render
