#pragma once

#include "khaoz/khaoz_render.h"

namespace khaoz::render {

struct prepared_frame {
    khaoz_render_frame_view view{};
    khaoz_render_prepare_results results{};
};

bool read_frame_packet(const void* packet, uint32_t size, prepared_frame& frame,
                       khaoz_render_refusal& refusal) noexcept;

} // namespace khaoz::render
