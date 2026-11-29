#pragma once

#include "physics/shapes/shape_store.hpp"

#include <optional>

namespace khaoz::physics {

struct CapsuleAxis {
    JPH::Vec3 center;
    JPH::Vec3 direction;
    float radius;
    float half_length;
};

struct HullFeatureTouch {
    JPH::Vec3 point;
    JPH::Vec3 normal;
    uint32_t face;
};

std::optional<HullFeatureTouch> hull_feature_touch(const PartitionedHull& hull, const CapsuleAxis& capsule);

} // namespace khaoz::physics
