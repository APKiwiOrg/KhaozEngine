#pragma once

#include <Jolt/Jolt.h>

#include <Jolt/Geometry/AABox.h>
#include <Jolt/Math/DVec3.h>
#include <Jolt/Math/Quat.h>

#include <cfloat>
#include <optional>

namespace khaoz::physics {

struct RepresentedLeaf;

std::optional<JPH::Mat44> cube_rotation(JPH::QuatArg rotation);

class BoxFaceBounds {
  public:
    void include(const RepresentedLeaf& leaf);
    double padding(JPH::Vec3Arg center, JPH::QuatArg rotation, const JPH::AABox& cached) const;

  private:
    JPH::DVec3 min_ = JPH::DVec3::sReplicate(DBL_MAX);
    JPH::DVec3 max_ = JPH::DVec3::sReplicate(-DBL_MAX);
};

} // namespace khaoz::physics
