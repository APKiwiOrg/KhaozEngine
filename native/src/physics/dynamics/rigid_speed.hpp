#pragma once

#include <Jolt/Jolt.h>

namespace khaoz::physics {

inline constexpr float max_rigid_speed = 0x1p63f;

inline bool supported_rigid_speed(JPH::Vec3Arg velocity) {
    return velocity.LengthSq() <= max_rigid_speed * max_rigid_speed;
}

} // namespace khaoz::physics
