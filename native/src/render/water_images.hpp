#pragma once

#include "khaoz/khaoz_render.h"

namespace khaoz::render {

struct frame_packet;

struct water_images {
    bool queued{};
    bool supported{};

    void pack(const frame_packet& packet);
};

} // namespace khaoz::render
