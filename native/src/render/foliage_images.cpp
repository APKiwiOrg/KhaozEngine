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
    batches.clear();
    queued = !packet.foliage_draws.empty() || !packet.foliage_casters.empty();
    supported = packet.foliage_casters.empty();
    const frustum_planes camera{packet.view.absolute_view_projection};
    const auto count = packet_row_count<khaoz_render_foliage_draw>(packet.foliage_draws);
    for (std::size_t index = 0; index < count; ++index) {
        const auto row = packet_row<khaoz_render_foliage_draw>(packet.foliage_draws, index);
        supported &= (row.flags & KHAOZ_RENDER_FOLIAGE_ANCHORED) == 0;
        const auto batch = packet.foliage_batches(row.batch_key).token;
        if (batch == 0)
            continue;
        const auto center = (xyz(row.bounds_min) + xyz(row.bounds_max)) * 0.5F;
        if ((row.flags & KHAOZ_RENDER_FOLIAGE_UNCULLED) != 0 || camera.intersects(center, row.cull_radius)) {
            draws.push_back(row);
            batches.push_back(batch);
        }
    }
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

foliage_batch_view foliage_images::packed_batch(std::size_t draw, foliage_batch_lookup published) const noexcept {
    const auto batch = published(draws[draw].batch_key);
    return batch.token == batches[draw] ? batch : foliage_batch_view{};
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
