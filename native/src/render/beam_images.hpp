#pragma once

#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::render {

struct beam_vertex {
    std::array<float, 3> position;
    std::array<float, 2> uv;
    std::array<float, 4> core;
    std::array<float, 4> glow;
    std::array<float, 4> shape;
    std::array<float, 4> animation;
};

struct beam_images {
    void pack(std::span<const std::byte> rows, const khaoz_render_effect_settings& settings,
              const khaoz_render_frame_view& view);

    std::vector<beam_vertex> vertices;
    bool queued{};
};

} // namespace khaoz::render
