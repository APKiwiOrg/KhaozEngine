#pragma once

#include "effect_depth_order.hpp"
#include "khaoz/khaoz_render.h"

#include <array>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render {

struct overlay_mesh_slot {
    std::array<float, 16> view_projection;
    std::array<float, 16> world;
    std::array<float, 32> padding;
};

inline constexpr uint32_t overlay_mesh_payload = 128;

static_assert(sizeof(overlay_mesh_slot) == 256);
static_assert(offsetof(overlay_mesh_slot, padding) == overlay_mesh_payload);

struct overlay_mesh_images {
    std::vector<overlay_mesh_slot> slots;
    std::vector<uint64_t> meshes;

    void pack(std::span<const std::byte> rows, const khaoz_render_effect_settings& settings,
              const khaoz_render_frame_view& view, std::span<const float, 16> raster);

  private:
    std::vector<effect_depth_entry> order_;
};

} // namespace khaoz::render
