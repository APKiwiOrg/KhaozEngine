#pragma once

#include <Jolt/Jolt.h>

#include <Jolt/Math/DVec3.h>
#include <Jolt/Math/Quat.h>

#include <cfloat>
#include <cmath>
#include <optional>

namespace JPH {
class Body;
} // namespace JPH

namespace khaoz::physics {

struct RepresentedLeaf;

inline constexpr double box_face_domain = 4096;
// Covers the binary32 rounding of Jolt's cached bounds inside the domain and a 2^-22 rotation residue.
inline constexpr double box_face_discovery_pad = 0x1p-6;

std::optional<JPH::Mat44> cube_rotation(JPH::QuatArg rotation);

inline JPH::DVec3 rounded_outward(JPH::DVec3 value, double toward) {
    for (uint32_t axis = 0; axis < 3; ++axis)
        value.SetComponent(axis, std::nextafter(value[axis], toward));
    return value;
}

struct BoxFaceFrame {
    JPH::Mat44 rotation;
    JPH::DVec3 center;
};

class BoxFaceBounds {
  public:
    void include(const RepresentedLeaf& leaf);
    std::optional<BoxFaceFrame> frame(const JPH::Body& body) const;

  private:
    JPH::DVec3 min_ = JPH::DVec3::sReplicate(DBL_MAX);
    JPH::DVec3 max_ = JPH::DVec3::sReplicate(-DBL_MAX);
};

} // namespace khaoz::physics
