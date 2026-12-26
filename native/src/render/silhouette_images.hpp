#pragma once

#include "interior_cut_image.hpp"

#include <vector>

namespace khaoz::render {

inline constexpr uint32_t silhouette_uniform_bytes = 192;

struct silhouette_slot {
    std::array<float, 16> view_projection;
    std::array<float, 16> world;
    frame_vec4 color;
    frame_vec4 params;
    frame_vec4 interior_window;
    frame_vec4 interior_heights;
    std::array<float, 16> unread;
};

static_assert(sizeof(silhouette_slot) == 256);
static_assert(offsetof(silhouette_slot, unread) == silhouette_uniform_bytes);

// One slot and one mesh per queued hull, in submission order. The slot of a mesh that is gone is not read.
struct silhouette_images {
    std::vector<silhouette_slot> slots;
    std::vector<uint64_t> meshes;

    void pack(std::span<const std::byte> rows, std::span<const float, 16> raster, std::span<const float, 3> origin,
              const interior_cut_image& interior);
    void drop_interior_cut() noexcept;
    bool image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept;
};

} // namespace khaoz::render
