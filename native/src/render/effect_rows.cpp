#include "effect_rows.hpp"

#include "buffer_limits.hpp"
#include "frame_packet.hpp"
#include "packet_rows.hpp"
#include "trail_images.hpp"

#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>

namespace khaoz::render {

std::optional<effect_row_error> check_effect_rows(const frame_packet& packet, bool settings_present) noexcept {
    if ((!packet.display_billboards.empty() || !packet.beams.empty() || !packet.trail_styles.empty() ||
         !packet.overlay_meshes.empty() || !packet.textured_billboards.empty() || !packet.particles.empty()) &&
        !settings_present)
        return effect_row_error{KHAOZ_RENDER_BLOCK_EFFECT_SETTINGS, KHAOZ_RENDER_REASON_BLOCK_MISSING, 0, 1, 0};

    const auto count = packet_row_count<khaoz_render_display_billboard>(packet.display_billboards);
    for (std::size_t i = 0; i < count; ++i) {
        const auto row = packet_row<khaoz_render_display_billboard>(packet.display_billboards, i);
        if (row.additive > 1)
            return effect_row_error{KHAOZ_RENDER_BLOCK_DISPLAY_BILLBOARDS, KHAOZ_RENDER_REASON_EFFECT_BLEND,
                                    static_cast<uint32_t>(i), 1, row.additive};
    }
    const auto textured = packet_row_count<khaoz_render_textured_billboard>(packet.textured_billboards);
    for (std::size_t i = 0; i < textured; ++i) {
        const auto row = packet_row<khaoz_render_textured_billboard>(packet.textured_billboards, i);
        const auto index = static_cast<uint32_t>(i);
        constexpr auto block = KHAOZ_RENDER_BLOCK_TEXTURED_BILLBOARDS;
        if (row.texture_key == 0)
            return effect_row_error{block, KHAOZ_RENDER_REASON_EFFECT_TEXTURE_KEY, index, 1, 0};
        if (row.additive > 1)
            return effect_row_error{block, KHAOZ_RENDER_REASON_EFFECT_BLEND, index, 1, row.additive};
    }
    const auto particles = packet_row_count<khaoz_render_particle>(packet.particles);
    for (std::size_t i = 0; i < particles; ++i) {
        const auto row = packet_row<khaoz_render_particle>(packet.particles, i);
        const auto index = static_cast<uint32_t>(i);
        constexpr auto block = KHAOZ_RENDER_BLOCK_PARTICLES;
        constexpr auto max_key = std::numeric_limits<uint32_t>::max();
        if (row.atlas_key > max_key)
            return effect_row_error{block, KHAOZ_RENDER_REASON_PARTICLE_TEXTURE_KEY, index, max_key, row.atlas_key};
        const auto max_motion = row.atlas_key != 0 ? max_key : 0u;
        if (row.motion_key > max_motion)
            return effect_row_error{block, KHAOZ_RENDER_REASON_PARTICLE_TEXTURE_KEY, index, max_motion, row.motion_key};
        if (row.atlas_key == 0)
            continue;
        constexpr auto max_dimension = static_cast<uint32_t>(std::numeric_limits<int32_t>::max());
        for (const auto dimension : {row.columns, row.rows}) {
            if (dimension == 0 || dimension > max_dimension)
                return effect_row_error{block, KHAOZ_RENDER_REASON_PARTICLE_GRID, index,
                                        dimension == 0 ? 1u : max_dimension, dimension};
        }
    }
    const auto trails = packet_row_count<khaoz_render_trail_style>(packet.trail_styles);
    const auto samples = packet_row_count<khaoz_render_trail_sample>(packet.trail_samples);
    uint64_t segments = 0;
    for (std::size_t i = 0; i < trails; ++i) {
        const auto style = packet_row<khaoz_render_trail_style>(packet.trail_styles, i);
        const auto index = static_cast<uint32_t>(i);
        constexpr auto block = KHAOZ_RENDER_BLOCK_TRAIL_STYLES;
        if (style.additive > 1)
            return effect_row_error{block, KHAOZ_RENDER_REASON_EFFECT_BLEND, index, 1, style.additive};
        if (style.sample_count < 2)
            return effect_row_error{block, KHAOZ_RENDER_REASON_TRAIL_SEGMENT_COUNT, index, 2, style.sample_count};
        const auto end = uint64_t{style.first_sample} + style.sample_count;
        if (end > samples)
            return effect_row_error{block, KHAOZ_RENDER_REASON_TRAIL_SAMPLE_RANGE, index, samples, end};
        const auto left = items_left(6 * sizeof(trail_vertex), segments);
        if (style.sample_count - 1 > left)
            return effect_row_error{block, KHAOZ_RENDER_REASON_TRAIL_SEGMENT_COUNT, index, left,
                                    style.sample_count - 1};
        segments += style.sample_count - 1;
    }
    return std::nullopt;
}

} // namespace khaoz::render
