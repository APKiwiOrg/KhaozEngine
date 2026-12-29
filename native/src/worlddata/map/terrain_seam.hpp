#pragma once

#include "terrain_boundary.hpp"

#include <memory_resource>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// Validates an acquired seam in finding order, with optional retention of typed findings.
[[nodiscard]] bool validate_terrain_seam(const fp::FpScope& scope, const map_effective_view& view, std::string_view id,
                                         const surface_seam& seam, std::pmr::memory_resource& memory,
                                         std::pmr::vector<refusal>* findings = nullptr);

/// Validates owner addresses and heights for the stored corners of one acquired patch.
void validate_terrain_corner_dependencies(const fp::FpScope& scope, const map_effective_view& view,
                                          const surface_patch& patch, std::pmr::vector<refusal>& findings,
                                          std::pmr::memory_resource& memory);

} // namespace khaoz::worlddata::map
