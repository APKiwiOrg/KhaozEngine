#pragma once

#include "effect_depth_order.hpp"
#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::render {

struct particle_images {
    using instance = std::array<float, 24>;

    void pack(std::span<const std::byte> rows, const khaoz_render_effect_settings& settings,
              const khaoz_render_frame_view& view, const khaoz_render_post_settings& post,
              std::span<const float, 16> raster, bool fog);

    std::vector<instance> instances;
    std::vector<khaoz_render_particle_run> runs;
    std::array<float, 48> frame{};
    bool procedural{};

  private:
    std::vector<effect_depth_entry> order_;
};

} // namespace khaoz::render
