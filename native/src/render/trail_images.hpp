#pragma once

#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::render {

struct trail_vertex {
    std::array<float, 3> position;
    std::array<float, 3> uv;
    std::array<float, 4> color;
};

struct trail_rows {
    std::span<const std::byte> styles;
    std::span<const std::byte> samples;
};

struct trail_images {
    void pack(trail_rows rows, const khaoz_render_effect_settings& settings, const khaoz_render_frame_view& view);

    std::vector<trail_vertex> vertices;
    std::size_t additive_count{};

  private:
    std::vector<khaoz_render_trail_sample> samples_;
};

} // namespace khaoz::render
