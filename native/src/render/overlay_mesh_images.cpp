#include "overlay_mesh_images.hpp"

#include "packet_rows.hpp"

#include <algorithm>
#include <cstddef>

namespace khaoz::render {

void overlay_mesh_images::pack(std::span<const std::byte> rows, const khaoz_render_effect_settings& settings,
                               const khaoz_render_frame_view& view, std::span<const float, 16> raster) {
    const auto count = packet_row_count<khaoz_render_overlay_mesh>(rows);
    const auto eye = xyz(view.camera_position);
    const auto forward = xyz(settings.camera_forward);
    order_.clear();
    order_.reserve(count);
    for (std::size_t i = 0; i < count; ++i) {
        const auto row = packet_row<khaoz_render_overlay_mesh>(rows, i);
        const frame_vec3 center{row.world[12], row.world[13], row.world[14]};
        order_.push_back({effect_depth(center, eye, forward), i});
    }
    sort_effect_depth(order_);

    slots.resize(count);
    meshes.resize(count);
    for (std::size_t i = 0; const auto& entry : order_) {
        const auto row = packet_row<khaoz_render_overlay_mesh>(rows, entry.index);
        auto& slot = slots[i];
        std::ranges::copy(raster, slot.view_projection.begin());
        std::ranges::copy(row.world, slot.world.begin());
        for (std::size_t axis = 0; axis < 3; ++axis)
            slot.world[12 + axis] -= view.render_origin[axis];
        meshes[i++] = row.mesh_key;
    }
}

} // namespace khaoz::render
