#pragma once

#include "worlddata/map/scene_acquisition_admission.hpp"
#include "worlddata/map/scoped_scene.hpp"

#include <cstdint>

namespace map_terrain_trace {

struct allowance {
    std::uint64_t bytes = 64ULL * 1024 * 1024;
    std::uint64_t faces = 262144;
};

inline khaoz::worlddata::map::scene_acquisition_admission admission(allowance requested = {}) {
    khaoz::worlddata::map::scene_acquisition_limits limits;
    limits.demand.prepared_bytes = static_cast<std::int64_t>(requested.bytes);
    limits.prepared_faces = static_cast<std::int32_t>(requested.faces);
    return khaoz::worlddata::map::scene_acquisition_admission(limits);
}

} // namespace map_terrain_trace
