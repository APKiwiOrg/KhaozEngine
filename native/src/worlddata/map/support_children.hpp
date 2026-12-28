#pragma once

#include "prefab_remap.hpp"
#include "support_payload.hpp"

namespace khaoz::worlddata::map {

/// Splits a support into ordered surface and record children, scoped to the placement's resource.
[[nodiscard]] prefab_remap_result split_support_children(std::string_view placement_id, std::string_view resource_id,
                                                          const support_payload& support) noexcept;

} // namespace khaoz::worlddata::map
