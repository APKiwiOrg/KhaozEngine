#pragma once

#include "khaoz/khaoz_dynamics.h"
#include "physics/shapes/shape_store.hpp"

#include <Jolt/Physics/Constraints/TwoBodyConstraint.h>

namespace khaoz::physics {

struct ConstraintEntry {
    UnassignedBody anchor;
    JPH::Ref<JPH::TwoBodyConstraint> joint;
    JPH::Ref<JPH::TwoBodyConstraintSettings> settings;
    khaoz_token token = 0;
    khaoz_token body_a = 0;
    khaoz_token body_b = 0;
    uint64_t logical_id = 0;
    uint32_t kind = 0;
    uint32_t drive = 0;
    float target = 0;
    float reference = 0;
    float max_speed = 0;
    float max_force = 0;
    float frequency = 0;
    float damping = 0;
};

bool constraint_drive_supported(const auto& constraint) {
    switch (constraint.drive) {
    case KHAOZ_DRIVE_NONE:
        return true;
    case KHAOZ_DRIVE_HINGE_VELOCITY:
    case KHAOZ_DRIVE_HINGE_ANGLE:
        return constraint.kind == KHAOZ_CONSTRAINT_HINGE;
    case KHAOZ_DRIVE_SLIDER_VELOCITY:
    case KHAOZ_DRIVE_SLIDER_POSITION:
        return constraint.kind == KHAOZ_CONSTRAINT_SLIDER;
    case KHAOZ_DRIVE_DISTANCE_LENGTH:
        return constraint.kind == KHAOZ_CONSTRAINT_DISTANCE;
    default:
        return false;
    }
}

khaoz_status prepare_constraint(JPH::BodyInterface& bodies, JPH::Body* a, JPH::Body* b,
                                const khaoz_constraint_desc& desc, ConstraintEntry& entry,
                                khaoz_operation_error& error);
void wake_constraint(JPH::BodyInterface& bodies, const ConstraintEntry& entry);

} // namespace khaoz::physics
