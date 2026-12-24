#pragma once

#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>

namespace khaoz::render::test {

// A frame with two skinned rows over a palette of six matrices.
struct skin_packet {
    static constexpr uint32_t palette_bones = 6;

    khaoz_render_packet_header header{KHAOZ_RENDER_PACKET_VERSION, sizeof(header), sizeof(skin_packet), 4};
    std::array<khaoz_render_packet_block, 4> blocks{{
        {KHAOZ_RENDER_BLOCK_FRAME_VIEW, offsetof(skin_packet, view), sizeof(khaoz_render_frame_view), 1,
         sizeof(khaoz_render_frame_view), 0},
        {KHAOZ_RENDER_BLOCK_SKINNED_INSTANCES, offsetof(skin_packet, rows), 2 * sizeof(khaoz_render_skinned_instance),
         2, sizeof(khaoz_render_skinned_instance), 0},
        {KHAOZ_RENDER_BLOCK_BONE_PALETTE, offsetof(skin_packet, bones),
         palette_bones * sizeof(khaoz_render_bone_matrix), palette_bones, sizeof(khaoz_render_bone_matrix), 0},
        {KHAOZ_RENDER_BLOCK_SKINNING_SETTINGS, offsetof(skin_packet, skinning), sizeof(khaoz_render_skinning_settings),
         1, sizeof(khaoz_render_skinning_settings), 0},
    }};
    khaoz_render_frame_view view{};
    std::array<khaoz_render_skinned_instance, 2> rows{};
    std::array<khaoz_render_bone_matrix, palette_bones> bones{};
    khaoz_render_skinning_settings skinning{};
};

} // namespace khaoz::render::test
