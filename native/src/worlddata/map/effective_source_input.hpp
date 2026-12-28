#pragma once

#include "space_effective_view.hpp"

#include <span>
#include <string_view>

namespace khaoz::worlddata::map {

struct effective_patch_input {
    const surface_patch* patch;
    std::string_view digest;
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
