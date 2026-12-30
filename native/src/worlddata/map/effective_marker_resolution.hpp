#pragma once

#include "effective_annotation_digest.hpp"
#include "effective_markers.hpp"
#include "effective_seats.hpp"

namespace khaoz::worlddata::map {

struct effective_marker_support {
    std::string_view id;
    effective_support answer;
};

struct effective_marker_resolution {
    std::vector<prefab_marker> intent;
    std::vector<effective_marker> markers;
    std::vector<effective_marker_support> supports;
};

using effective_marker_resolution_result = std::variant<effective_marker_resolution, refusal>;

/// Resolves captured markers in encounter order and publishes them in ordinal ID order.
[[nodiscard]] effective_marker_resolution_result
resolve_effective_markers(std::span<const effective_marker_candidate> candidates,
                          const effective_product_source& source, std::span<const std::string_view> asset_hashes,
                          const space_query_limits& limits, scene_surface_admission* admission = nullptr) noexcept;

} // namespace khaoz::worlddata::map
