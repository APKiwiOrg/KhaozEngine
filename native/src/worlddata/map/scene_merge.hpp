#pragma once

#include "scene_generation.hpp"

namespace khaoz::worlddata::map {

struct scene_merge_result {
    effective_authored_rows authored;
    std::string_view root_digest;
};

/// Merges the selections in owner-ID order and holds all input tables through effective resolution.
[[nodiscard]] std::variant<scene_merge_result, refusal>
merge_scene_owners(std::shared_ptr<const scene_generation> source,
                   std::span<const std::string_view> owner_ids) noexcept;

} // namespace khaoz::worlddata::map
