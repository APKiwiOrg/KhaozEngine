#pragma once

#include "tile_ground_output.hpp"
#include "tile_ground_source.hpp"

namespace khaoz::render::producers {

/// The ground of one region and plane as KhaozEngine.TileWorld.TileGroundMesher defines it: a range per tile, or per
/// coarse cell. The caller holds an FpScope.
[[nodiscard]] ground_mesh mesh_tile_ground(tile_ground_source& source);

} // namespace khaoz::render::producers
