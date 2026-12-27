#pragma once

#include "effect_depth_order.hpp"
#include "effect_geometry.hpp"
#include "khaoz/khaoz_render.h"

#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::render {

struct textured_billboard_images {
    void pack(std::span<const std::byte> rows, const khaoz_render_effect_settings& settings,
              const khaoz_render_frame_view& view);

    std::vector<billboard_vertex> vertices;
    std::vector<khaoz_render_textured_billboard_run> runs;

  private:
    std::vector<effect_depth_entry> order_;
};

} // namespace khaoz::render
