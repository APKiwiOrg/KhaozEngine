#pragma once

#include "map_text.hpp"
#include "space_effective_view.hpp"

#include <algorithm>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// The records of a patch that count, by name and in ordinal order, when a scene has read the patch for one of them.
using held_record_ids = std::vector<std::string_view>;

/// Without a list all records of the patch count.
[[nodiscard]] inline bool record_counts(const held_record_ids* held, std::string_view id) noexcept {
    return held == nullptr || std::ranges::binary_search(*held, id, ordinal_less{});
}

struct effective_patch_input {
    const surface_patch* patch;
    std::string_view digest;
    const held_record_ids* held = nullptr;
};

struct effective_record_pose {
    std::string_view id;
    space_pose pose;
};

/// Geometry borrowed from one immutable effective context, whose owner is passed with the input.
struct effective_source_input {
    std::span<const effective_surface> surfaces;
    /// In patch-key order.
    std::span<const effective_patch_input> patches;
    /// In ordinal ID order, with absent poses omitted.
    std::span<const effective_record_pose> record_poses;
    std::string_view digest;
    std::span<const space_storey> storeys{};
};

} // namespace khaoz::worlddata::map
