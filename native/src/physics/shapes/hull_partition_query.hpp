#pragma once

#include "physics/shapes/shape_store.hpp"

#include <optional>

namespace JPH {
class Body;
}

namespace khaoz::physics {

struct PartitionHit {
    JPH::Vec3 point;
    JPH::Vec3 normal;
    float distance;
    uint32_t feature;
};

std::optional<PartitionHit> query_partitioned_hull(const JPH::Body& body, const PartitionedBody& installed,
                                                   const RepresentedGeometry& geometry, uint32_t leaf,
                                                   const khaoz_query& request);

} // namespace khaoz::physics
