#pragma once

#include "frame_math.hpp"

#include <vector>

namespace khaoz::render {

struct frame_packet;

inline constexpr uint32_t outline_uniform_bytes = 192;

struct outline_slot {
    std::array<float, 16> view_projection;
    std::array<float, 16> world;
    frame_vec4 params;
    frame_vec4 render_origin;
    frame_vec4 interior_window;
    frame_vec4 interior_heights;
    std::array<float, 16> unread;
};

struct outline_composite {
    frame_vec4 color;
    frame_vec4 params;
    frame_vec4 mode;
};

static_assert(sizeof(outline_slot) == 256);
static_assert(offsetof(outline_slot, unread) == outline_uniform_bytes);
static_assert(sizeof(outline_composite) == 48);

struct outline_run {
    uint32_t first;
    uint32_t count;
    bool occluded;
};

// The parts that draw, in submission order, and the groups that have one. The outline masks read a part per slot.
struct outline_images {
    std::vector<outline_slot> slots;
    std::vector<uint64_t> meshes;
    std::vector<outline_run> groups;
    std::vector<outline_composite> composites;
    bool queued{};
    bool supported{};

    void pack(const frame_packet& packet, std::span<const float, 16> projection, bool mipped);
    bool image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept;
};

} // namespace khaoz::render
