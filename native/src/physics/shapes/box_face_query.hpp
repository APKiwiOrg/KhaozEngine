#pragma once

#include "khaoz/khaoz_shapes.h"
#include "physics/shapes/box_face_bounds.hpp"

#include <Jolt/Geometry/AABox.h>

#include <optional>

namespace khaoz::physics {

enum class BoxFaceStatus : uint8_t { unclassified, clear, hit };

struct BoxFaceHit {
    BoxFaceStatus status = BoxFaceStatus::unclassified;
    float distance = 0;
    JPH::Vec3 point = JPH::Vec3::sZero();
    JPH::Vec3 normal = JPH::Vec3::sZero();
};

// An upright capsule request whose swept envelope lies inside the box face domain.
class BoxFaceProbe {
  public:
    static std::optional<BoxFaceProbe> make(const khaoz_query& request, float half_height);
    JPH::AABox search_bounds() const;
    BoxFaceHit classify(const BoxFaceFrame& frame, const RepresentedLeaf& leaf) const;

  private:
    BoxFaceProbe() = default;

    JPH::DVec3 start_ = JPH::DVec3::sZero();
    JPH::DVec3 direction_ = JPH::DVec3::sZero();
    JPH::DVec3 lower_ = JPH::DVec3::sZero();
    JPH::DVec3 upper_ = JPH::DVec3::sZero();
    double range_ = 0;
    double radius_ = 0;
    double half_height_ = 0;
    bool penetration_ = false;
};

} // namespace khaoz::physics
