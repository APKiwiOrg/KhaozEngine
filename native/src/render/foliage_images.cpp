#include "foliage_images.hpp"

#include "frame_packet.hpp"
#include "frustum_planes.hpp"
#include "packet_rows.hpp"

#include <algorithm>

namespace khaoz::render {

void foliage_images::pack(const frame_packet& packet) {
    slots.resize(packet_row_count<khaoz_render_foliage_uniforms>(packet.foliage_uniforms));
    for (std::size_t index = 0; index < slots.size(); ++index)
        slots[index].uniforms = packet_row<khaoz_render_foliage_uniforms>(packet.foliage_uniforms, index);

    draws.clear();
    casters.clear();
    queued = !packet.foliage_draws.empty() || !packet.foliage_casters.empty();
    supported = true;
    const frustum_planes camera{packet.view.absolute_view_projection};
    const auto collect = [&](std::span<const std::byte> rows, auto& patches, const auto& wanted) {
        const auto count = packet_row_count<khaoz_render_foliage_draw>(rows);
        for (std::size_t index = 0; index < count; ++index) {
            const auto row = packet_row<khaoz_render_foliage_draw>(rows, index);
            supported &= (row.flags & KHAOZ_RENDER_FOLIAGE_ANCHORED) == 0;
            if (packet.foliage_batches(row.batch_key).token != 0 && wanted(row))
                patches.push_back(row);
        }
    };
    collect(packet.foliage_draws, draws, [&](const khaoz_render_foliage_draw& row) {
        const auto center = (xyz(row.bounds_min) + xyz(row.bounds_max)) * 0.5F;
        return (row.flags & KHAOZ_RENDER_FOLIAGE_UNCULLED) != 0 || camera.intersects(center, row.cull_radius);
    });
    collect(packet.foliage_casters, casters, [](const auto&) { return true; });
}

bool foliage_images::image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept {
    switch (kind) {
    case KHAOZ_RENDER_IMAGE_FOLIAGE_SLOTS:
        bytes = std::as_bytes(std::span{slots});
        return true;
    case KHAOZ_RENDER_IMAGE_FOLIAGE_DRAWS:
        bytes = std::as_bytes(std::span{draws});
        return true;
    default:
        return false;
    }
}

void repeat_submission(khaoz_render_foliage_uniforms& uniforms) noexcept {
    std::ranges::copy(xyz(std::span{uniforms.focus_radius}.first<3>()), uniforms.previous_focus);
    uniforms.previous_focus[3] = uniforms.wind_time[2];
    std::ranges::copy(uniforms.interactors, uniforms.previous_interactors);
    std::ranges::copy(uniforms.strengths, uniforms.previous_strengths);
    std::ranges::copy(uniforms.agitation, uniforms.previous_agitation);
    uniforms.wind_fade[2] = uniforms.wind_fade[1];
}

} // namespace khaoz::render
