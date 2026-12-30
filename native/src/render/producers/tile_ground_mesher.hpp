#pragma once

#include "common/fp_scope.hpp"
#include "tile_ground_output.hpp"
#include "tile_ground_source.hpp"

namespace khaoz::render::producers {

/// The ground of one region and plane as KhaozEngine.TileWorld.TileGroundMesher defines it: a range per tile, or per
/// coarse cell.
[[nodiscard]] ground_mesh mesh_tile_ground(const fp::FpScope& scope, tile_ground_source& source);

} // namespace khaoz::render::producers
