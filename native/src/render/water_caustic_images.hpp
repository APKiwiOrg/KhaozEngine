#pragma once

#include "frame_math.hpp"
#include "water_caustic_plan.hpp"

#include <cstddef>

namespace khaoz::render {

// The parameter block of the caustic shaders, in its declared order.
struct water_caustic_uniform {
    frame_vec4 window, atlas, rect, sun_travel, still_ray, wave_params, detail_params, swell_params, swell_shape,
        ripple_spectrum, footprint_params, render_origin;
};

struct water_caustic_slot {
    water_caustic_uniform uniform;
    std::array<float, 16> reserved;
};

static_assert(sizeof(water_caustic_uniform) == 192);
static_assert(sizeof(water_caustic_slot) == KHAOZ_RENDER_WATER_CAUSTIC_SLOT_BYTES);

// The patches of one body in the instance stream, slice by slice.
struct water_caustic_patches {
    uint32_t first;
    uint32_t count;
};

struct water_caustic_images {
    static constexpr uint32_t patch_cells = 32;
    // Every patch of the window in each slice.
    static constexpr uint32_t maximum_body_instances = 1024;

    water_caustic_plan plan;
    std::vector<water_caustic_slot> slots;
    // Patch corners in cells of the window, then the slice.
    std::vector<frame_vec3> instances;
    std::vector<water_caustic_patches> patches;
    // What the atlases hold once this view has grown them. The slots and the receivers address it.
    uint32_t atlas_layers{};

    void pack(const frame_packet& packet);
    // The corner of the window, its reciprocal extent and the layers of the atlas, for the lit receivers.
    [[nodiscard]] frame_vec4 receiver_window() const noexcept;
    bool image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept;

  private:
    void append_patches(const water_rectangle& area);
};

} // namespace khaoz::render
