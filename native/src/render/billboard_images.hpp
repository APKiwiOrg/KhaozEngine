#pragma once

#include "effect_depth_order.hpp"
#include "effect_geometry.hpp"
#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::render {

struct billboard_images {
    void pack(std::span<const std::byte> rows, const khaoz_render_effect_settings& settings,
              const khaoz_render_frame_view& view);

    std::vector<billboard_vertex> vertices;
    std::size_t additive_count{};

  private:
    std::vector<effect_depth_entry> sorted_;
};

} // namespace khaoz::render
