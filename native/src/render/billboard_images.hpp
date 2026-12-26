#pragma once

#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::render {

struct billboard_vertex {
    std::array<float, 3> position;
    std::array<float, 2> uv;
    std::array<float, 4> color;
};

struct billboard_images {
    void pack(std::span<const std::byte> rows, const khaoz_render_effect_settings& settings,
              const khaoz_render_frame_view& view);

    std::vector<billboard_vertex> vertices;
    std::size_t additive_count{};

  private:
    struct sorted_sprite {
        float depth;
        std::size_t index;
    };

    std::vector<sorted_sprite> sorted_;
};

} // namespace khaoz::render
