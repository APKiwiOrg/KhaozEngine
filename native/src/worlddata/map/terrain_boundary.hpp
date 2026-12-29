#pragma once

#include "terrain_canonical.hpp"
#include "terrain_preparation.hpp"

#include <map>
#include <memory_resource>

namespace khaoz::worlddata::map {

struct terrain_address_less {
    [[nodiscard]] bool operator()(lattice_address first, lattice_address second) const noexcept;
};

using terrain_boundary_vertices = std::pmr::map<lattice_address, exact_point, terrain_address_less>;

/// Bounds the native rows used to resolve a patch's stored boundary vertices.
[[nodiscard]] std::uint64_t terrain_boundary_bytes(const surface_patch_view& patch) noexcept;

/// Resolves stored corners, midpoints and edge subdivisions of one acquired patch.
[[nodiscard]] terrain_boundary_vertices terrain_boundary(const fp::FpScope& scope, const ground_surface& surface,
                                                         const surface_patch& patch, std::pmr::memory_resource& memory);

void capture_terrain_wall(const fp::FpScope& scope, const map_effective_view& view, std::string_view id,
                          const wall_strip& strip, const boundary_chain& lower, const boundary_chain& upper,
                          scene_acquisition_admission::workspace& admission,
                          std::pmr::vector<terrain_canonical_face>& rows, std::pmr::memory_resource& memory);

} // namespace khaoz::worlddata::map
