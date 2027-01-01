#pragma once

#include "effective_children.hpp"
#include "scene_merge.hpp"
#include "scene_native.hpp"

namespace khaoz::worlddata::map {

struct scene_effective_input {
    effective_enumeration_options enumeration;
    std::span<const std::size_t> native_rows;
    std::size_t native_patch_count;
};

/// Joins the selected declarations and verified patch leases onto the merged owner rows.
[[nodiscard]] scene_effective_input make_scene_effective_input(const std::shared_ptr<const scene_generation>& source,
                                                               scene_merge_result owners, scene_native_input native,
                                                               std::span<const std::string_view> declared,
                                                               bool compose_native);

[[nodiscard]] scene_effective_input make_scene_effective_input(const std::shared_ptr<const scene_generation>& source,
                                                               scene_merge_result owners, scene_native_input native,
                                                               std::span<const std::string_view> declared,
                                                               bool compose_native, scene_paint_input paint);

} // namespace khaoz::worlddata::map
