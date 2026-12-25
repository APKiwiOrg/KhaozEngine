#pragma once

#include "skinned_rows.hpp"

namespace khaoz::render {

// Managed drops such a part before it looks at its mesh or its pose.
[[nodiscard]] bool fully_dissolved(const khaoz_render_outline_part& part) noexcept;

struct outline_pose_failure {
    khaoz_render_block_kind block;
    uint32_t part;
    uint64_t expected;
    uint64_t actual;
};

// Finds the first skinned part that would draw and whose pose does not fit its mesh or leaves the packet's matrices.
[[nodiscard]] std::optional<outline_pose_failure>
check_outline_poses(std::span<const std::byte> parts, std::size_t bones, skinned_mesh_lookup meshes) noexcept;

struct outline_rows {
    std::span<const std::byte> groups;
    std::span<const std::byte> parts;
};

struct outline_room_failure {
    uint32_t group;
    uint64_t expected;
    uint64_t actual;
};

// Finds the first group that no longer fits the buffers of a view. Groups can share parts, and each group takes a slot
// and a pose of its own for every one of them. The ranges must lie inside the parts.
[[nodiscard]] std::optional<outline_room_failure> check_outline_room(const outline_rows& rows,
                                                                     skinned_mesh_lookup meshes, bool on_cpu) noexcept;

} // namespace khaoz::render
