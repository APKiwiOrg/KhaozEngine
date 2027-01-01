#pragma once

#include "scene_generation.hpp"

namespace khaoz::worlddata::map {

struct scene_merge_result {
    effective_authored_rows authored;
    std::string_view root_digest;
};

/// Merges the selections in owner-ID order and holds all input tables through effective resolution. A source that reads
/// for the answer can end the window here, and its scene_refused goes to the caller.
[[nodiscard]] std::variant<scene_merge_result, refusal> merge_scene_owners(std::shared_ptr<const scene_source> source,
                                                                           std::span<const std::string_view> owner_ids);

} // namespace khaoz::worlddata::map
