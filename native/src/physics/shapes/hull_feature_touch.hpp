#pragma once

#include "physics/shapes/hull_contact_frame.hpp"

#include <optional>

namespace khaoz::physics {

struct HullFeatureContact {
    JPH::Vec3 point;
    JPH::Vec3 normal;
    uint32_t face;
    float depth;
    bool separated;
    bool closing;
};

std::optional<HullFeatureContact> hull_feature_contact(const PartitionedHull& hull, const HullContactFrame& capsule);

} // namespace khaoz::physics
