#include "particle_images.hpp"

#include "packet_rows.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>

namespace khaoz::render {

void particle_images::pack(std::span<const std::byte> rows, const khaoz_render_effect_settings& settings,
                           const khaoz_render_frame_view& view, const khaoz_render_post_settings& post,
                           std::span<const float, 16> raster, bool fog) {
    static_assert(sizeof(khaoz_render_particle) == 112);
    static_assert(sizeof(khaoz_render_effect_settings) == 160);

    runs.clear();
    order_.clear();
    const auto count = packet_row_count<khaoz_render_particle>(rows);
    instances.resize(count);
    procedural = true;
    if (count == 0)
        return;

    std::ranges::copy(raster, frame.begin());
    std::ranges::copy(settings.particle_inverse_raster, frame.begin() + 16);
    std::ranges::copy(settings.particle_right, frame.begin() + 32);
    std::ranges::copy(settings.particle_up, frame.begin() + 36);
    const auto eye = xyz(view.camera_position);
    const auto origin = xyz(view.render_origin);
    const auto relative_eye = eye - origin;
    frame[40] = relative_eye[0];
    frame[41] = relative_eye[1];
    frame[42] = relative_eye[2];
    frame[43] = view.effect_time_seconds;
    frame[44] = managed_max(settings.particle_soft_fade, 0.0F);
    frame[45] = settings.particle_full_quality != 0 ? 1.0F : 0.0F;
    frame[46] = post.clear_color[0];
    frame[47] = fog ? 1.0F : 0.0F;

    order_.reserve(count);
    const auto forward = xyz(settings.camera_forward);
    for (std::size_t i = 0; i < count; ++i)
        order_.push_back({effect_depth(xyz(packet_row<khaoz_render_particle>(rows, i).center), eye, forward), i});
    sort_effect_depth(order_);

    for (std::size_t i = 0; i < count; ++i) {
        const auto row = packet_row<khaoz_render_particle>(rows, order_[i].index);
        procedural = procedural && row.atlas_key == 0;
        const auto position = xyz(row.center) - origin;
        const auto additive = (row.flags & KHAOZ_RENDER_PARTICLE_ADDITIVE) != 0 ? 1.0F : 0.0F;
        instances[i] = {position[0],     position[1],
                        position[2],     row.size,
                        row.velocity[0], row.velocity[1],
                        row.velocity[2], row.rotation,
                        row.color[0],    row.color[1],
                        row.color[2],    row.color[3],
                        row.shape[0],    row.shape[1],
                        row.shape[2],    row.shape[3],
                        row.stretch,     additive,
                        row.orientation, row.soft_fade_scale <= 0.0F ? 1.0F : row.soft_fade_scale};
    }
    runs.push_back({0, 0, 0, static_cast<uint32_t>(count)});
}

} // namespace khaoz::render
