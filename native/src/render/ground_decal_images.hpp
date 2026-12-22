#pragma once

#include "frame_math.hpp"
#include "khaoz/khaoz_render.h"

#include <vector>

namespace khaoz::render {

struct frame_packet;

enum class decal_stage : uint8_t { blob_shadows, ground_decals };

inline constexpr std::size_t decal_stage_count = 2;

struct decal_frame_uniform {
    std::array<float, 16> inverse_view_projection;
    frame_vec4 time_quality;
    frame_vec4 render_origin;
};

inline constexpr uint32_t decal_frame_slot_bytes = 256;

struct decal_frame_slot {
    decal_frame_uniform uniform;
    std::array<float, 40> reserved;
};

struct decal_instance {
    frame_vec4 screen_rect, center, size, fill, outline, params, gate, pattern, energy, extra, accent, misc;
};

static_assert(sizeof(decal_frame_uniform) == 96);
static_assert(sizeof(decal_frame_slot) == decal_frame_slot_bytes);
static_assert(sizeof(decal_instance) == 192);

struct decal_run {
    int32_t blend;
    bool background;
    uint32_t start;
    uint32_t count;
};

struct decal_batch {
    std::vector<decal_instance> instances;
    std::vector<decal_run> runs;

    void clear() noexcept;
    void append(const decal_instance& instance, int32_t blend, bool background);
};

struct ground_decal_images {
    std::array<decal_frame_slot, decal_stage_count> frame{};
    std::array<decal_batch, decal_stage_count> batches;
    bool supported{};

    void pack(const frame_packet& packet, std::span<const float, 16> raster, bool atmosphere);
    [[nodiscard]] const decal_batch& batch(decal_stage stage) const noexcept {
        return batches[static_cast<std::size_t>(stage)];
    }
    [[nodiscard]] uint32_t instance_count() const noexcept {
        return static_cast<uint32_t>(batches[0].instances.size() + batches[1].instances.size());
    }
    bool image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept;
};

} // namespace khaoz::render
