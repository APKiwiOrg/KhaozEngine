#pragma once

#include "frame_math.hpp"
#include "gfx/device.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>

namespace khaoz::render {

using anchor_position = std::array<int64_t, 3>;

// What the vertices of anchored plants read: the anchor from the render origin, and the anchor itself.
struct foliage_anchor_block {
    std::array<float, 4> relative{};
    std::array<float, 4> absolute{};
    std::array<std::byte, 224> unread{};
};

static_assert(sizeof(foliage_anchor_block) == 256);

[[nodiscard]] constexpr foliage_anchor_block anchor_block(const anchor_position& anchor,
                                                          const frame_vec3& origin) noexcept {
    foliage_anchor_block block;
    for (std::size_t axis = 0; axis < anchor.size(); ++axis) {
        block.relative[axis] = anchor_relative(anchor[axis], origin[axis], 0.0F);
        block.absolute[axis] = static_cast<float>(anchor[axis]);
    }
    return block;
}

// Where the plants of a batch stand, with the block that tells their programs. It leaves with the batch.
struct foliage_anchor {
    struct view {
        int64_t frame;
        frame_vec3 origin;
        bool operator==(const view&) const = default;
    };

    anchor_position position{};
    gfx::owned_handle<gfx::object_kind::buffer> block;
    gfx::owned_handle<gfx::object_kind::resource_set> set;
    std::optional<view> written; // The view that the block was last recorded for.
};

} // namespace khaoz::render
