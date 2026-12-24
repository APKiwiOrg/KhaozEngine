#pragma once

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render {

inline constexpr uint32_t bounded_water_uniform_bytes = 128;

struct bounded_water_slot {
    std::array<float, 16> local_to_render;
    std::array<float, 16> render_to_local;
    std::array<float, 32> unread;
};

static_assert(sizeof(bounded_water_slot) == 256);
static_assert(offsetof(bounded_water_slot, unread) == bounded_water_uniform_bytes);

// One transform and one mesh per queued surface, in submission order. The slot of a mesh that is gone is not read.
struct bounded_water_images {
    std::vector<bounded_water_slot> transforms;
    std::vector<uint64_t> meshes;

    void pack(std::span<const std::byte> rows);
    bool image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept;
};

} // namespace khaoz::render
