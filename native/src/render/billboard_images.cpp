#include "billboard_images.hpp"

#include "packet_rows.hpp"

#include <cstddef>

namespace khaoz::render {

void billboard_images::pack(std::span<const std::byte> rows, const khaoz_render_effect_settings& settings,
                            const khaoz_render_frame_view& view) {
    using sprite = khaoz_render_display_billboard;
    vertices.clear();
    sorted_.clear();
    additive_count = 0;
    if (rows.empty())
        return;

    const auto forward = xyz(settings.camera_forward);
    const auto basis = settings.billboard_basis_valid == 0
                           ? effect_billboard_basis(forward)
                           : billboard_basis{xyz(settings.billboard_right), xyz(settings.billboard_up)};
    const auto eye = xyz(view.camera_position);
    const auto origin = xyz(view.render_origin);
    const auto emit = [&](const sprite& row) {
        const frame_vec4 color{row.color[0], row.color[1], row.color[2], row.color[3]};
        const auto quad = billboard_quad(xyz(row.center) - origin, row.size, basis, {0.0F, 0.0F, 1.0F, 1.0F}, color);
        vertices.insert(vertices.end(), quad.begin(), quad.end());
    };

    const auto count = packet_row_count<sprite>(rows);
    vertices.reserve(count * 6);
    for (std::size_t i = 0; i < count; ++i) {
        const auto row = packet_row<sprite>(rows, i);
        if (row.additive != 0)
            emit(row);
        else
            sorted_.push_back({effect_depth(xyz(row.center), eye, forward), i});
    }
    additive_count = vertices.size();

    sort_effect_depth(sorted_);
    for (const auto& row : sorted_)
        emit(packet_row<sprite>(rows, row.index));
}

} // namespace khaoz::render
