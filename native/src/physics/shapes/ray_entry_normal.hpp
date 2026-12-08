#pragma once

#include <Jolt/Jolt.h>

#include <Jolt/Physics/Collision/RayCast.h>
#include <Jolt/Physics/Collision/Shape/SubShapeID.h>

namespace JPH {
class Body;
}

namespace khaoz::physics {

JPH::Vec3 ray_surface_normal(const JPH::Body& body, JPH::SubShapeID subshape, const JPH::RRayCast& ray,
                             JPH::RVec3Arg point, float fraction);

} // namespace khaoz::physics
