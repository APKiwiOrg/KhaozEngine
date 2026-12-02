#include "physics/world/world.hpp"

#include "physics/world/fp_scope.hpp"

#include <Jolt/Physics/Body/BodyCreationSettings.h>
#include <Jolt/Physics/Collision/Shape/EmptyShape.h>
#include <Jolt/Physics/Constraints/DistanceConstraint.h>
#include <Jolt/Physics/Constraints/HingeConstraint.h>
#include <Jolt/Physics/Constraints/SixDOFConstraint.h>
#include <Jolt/Physics/Constraints/SliderConstraint.h>

#include <cmath>
#include <span>

namespace khaoz::physics {
namespace {

using Axis = JPH::SixDOFConstraintSettings::EAxis;

constexpr auto local = JPH::EConstraintSpace::LocalToBodyCOM;

JPH::Vec3 axis(khaoz_vec3 value) { return to_vec(value).NormalizedOr(JPH::Vec3::sAxisY()); }

bool has_spring_tuning(const khaoz_constraint_desc& desc) { return desc.stiffness > 0.0f || desc.damping_ratio > 0.0f; }

bool has_effective_angular_stop(const khaoz_constraint_desc& desc) {
    return desc.has_angular_limit != 0 && (desc.minimum > -JPH::JPH_PI || desc.maximum < JPH::JPH_PI);
}

bool valid_drive(const khaoz_constraint_desc& desc) {
    switch (desc.drive) {
    case KHAOZ_DRIVE_NONE:
        return true;
    case KHAOZ_DRIVE_HINGE_VELOCITY:
    case KHAOZ_DRIVE_HINGE_ANGLE:
        return desc.kind == KHAOZ_CONSTRAINT_HINGE;
    case KHAOZ_DRIVE_SLIDER_VELOCITY:
    case KHAOZ_DRIVE_SLIDER_POSITION:
        return desc.kind == KHAOZ_CONSTRAINT_SLIDER;
    case KHAOZ_DRIVE_DISTANCE_LENGTH:
        return desc.kind == KHAOZ_CONSTRAINT_DISTANCE;
    default:
        return false;
    }
}

bool valid_constraint(const khaoz_constraint_desc& desc) {
    if (desc.logical_id == 0 || (desc.a.body == 0 && desc.b.body == 0) || desc.a.body == desc.b.body ||
        !valid_drive(desc) || !finite(desc.a.anchor) ||
        (desc.kind != KHAOZ_CONSTRAINT_WELD && !finite(desc.b.anchor)) || !std::isfinite(desc.stiffness) ||
        !std::isfinite(desc.damping_ratio))
        return false;
    if (desc.drive != KHAOZ_DRIVE_NONE &&
        (!std::isfinite(desc.target) || !std::isfinite(desc.max_speed) || !std::isfinite(desc.max_force)))
        return false;
    if (desc.kind == KHAOZ_CONSTRAINT_HINGE &&
        (!finite(desc.a.axis) || !finite(desc.b.axis) || desc.has_angular_limit > 1))
        return false;
    if (desc.kind == KHAOZ_CONSTRAINT_SLIDER && !finite(desc.a.axis))
        return false;
    const bool limited = desc.kind == KHAOZ_CONSTRAINT_SLIDER || desc.kind == KHAOZ_CONSTRAINT_DISTANCE ||
                         (desc.kind == KHAOZ_CONSTRAINT_HINGE && desc.has_angular_limit != 0);
    return !limited || (std::isfinite(desc.minimum) && std::isfinite(desc.maximum) && desc.minimum <= desc.maximum);
}

template <class Settings>
JPH::TwoBodyConstraint* create_joint(const Settings& settings, JPH::Body& a, JPH::Body& b, ConstraintEntry& entry) {
    entry.settings = new Settings(settings);
    return settings.Create(a, b);
}

JPH::TwoBodyConstraint* build_spring_joint(JPH::Body& a, JPH::Body& b, JPH::Vec3Arg point_a, JPH::Vec3Arg point_b,
                                           const khaoz_constraint_desc& desc, ConstraintEntry& entry,
                                           const JPH::SpringSettings& spring) {
    const bool hinge = desc.kind == KHAOZ_CONSTRAINT_HINGE;
    const bool slider = desc.kind == KHAOZ_CONSTRAINT_SLIDER;
    constexpr Axis rotation_axes[]{Axis::RotationX, Axis::RotationY, Axis::RotationZ};
    const auto alignment_axes = desc.kind == KHAOZ_CONSTRAINT_BALL_SOCKET
                                    ? std::span<const Axis>{}
                                    : std::span<const Axis>{rotation_axes}.subspan(hinge ? 1u : 0u);
    JPH::SixDOFConstraintSettings settings;
    settings.mSpace = local;
    settings.mPosition1 = point_a;
    settings.mPosition2 = point_b;
    for (auto axis : {Axis::TranslationX, Axis::TranslationY, Axis::TranslationZ}) {
        settings.MakeFixedAxis(axis);
        settings.mLimitsSpringSettings[axis] = spring;
    }

    if (hinge || slider) {
        settings.mAxisX1 = axis(desc.a.axis);
        settings.mAxisY1 = settings.mAxisX1.GetNormalizedPerpendicular();
    }
    if (slider) {
        settings.mPosition1 += settings.mAxisX1 * entry.reference;
        settings.SetLimitedAxis(Axis::TranslationX, desc.minimum - entry.reference, desc.maximum - entry.reference);
    }
    if (!alignment_axes.empty()) {
        const auto relative = b.GetRotation().Conjugated() * a.GetRotation();
        settings.mAxisX2 = relative * settings.mAxisX1;
        settings.mAxisY2 = relative * settings.mAxisY1;
        if (hinge) {
            const auto axis_b = axis(desc.b.axis);
            settings.mAxisY2 = JPH::Quat::sFromTo(settings.mAxisX2, axis_b) * settings.mAxisY2;
            settings.mAxisX2 = axis_b;
        }
        for (auto axis : alignment_axes)
            settings.mMotorSettings[axis].mSpringSettings = spring;
    }

    auto* joint = static_cast<JPH::SixDOFConstraint*>(create_joint(settings, a, b, entry));
    for (auto axis : alignment_axes)
        joint->SetMotorState(axis, JPH::EMotorState::Position);
    if (entry.drive != KHAOZ_DRIVE_NONE) {
        const auto drive_axis = slider ? Axis::TranslationX : Axis::RotationX;
        auto& motor = joint->GetMotorSettings(drive_axis);
        if (slider)
            motor.SetForceLimit(entry.max_force);
        else
            motor.SetTorqueLimit(entry.max_force);
        joint->SetMotorState(drive_axis, JPH::EMotorState::Velocity);
    }
    auto& retained = static_cast<JPH::SixDOFConstraintSettings&>(*entry.settings);
    for (int axis = 0; axis < Axis::Num; ++axis)
        retained.mMotorSettings[axis] = joint->GetMotorSettings(static_cast<Axis>(axis));
    return joint;
}

JPH::TwoBodyConstraint* build_joint(JPH::Body& a, JPH::Body& b, const khaoz_constraint_desc& desc,
                                    ConstraintEntry& entry) {
    const auto point_a = to_vec(desc.a.anchor) - a.GetShape()->GetCenterOfMass();
    const auto point_b = to_vec(desc.b.anchor) - b.GetShape()->GetCenterOfMass();
    const auto rotation_a = a.GetRotation();
    const auto rotation_b_inverse = b.GetRotation().Conjugated();
    const JPH::SpringSettings spring(JPH::ESpringMode::FrequencyAndDamping, entry.frequency, entry.damping);
    switch (desc.kind) {
    case KHAOZ_CONSTRAINT_BALL_SOCKET:
        return build_spring_joint(a, b, point_a, point_b, desc, entry, spring);
    case KHAOZ_CONSTRAINT_HINGE: {
        if (has_spring_tuning(desc))
            return build_spring_joint(a, b, point_a, point_b, desc, entry, spring);
        JPH::HingeConstraintSettings settings;
        settings.mSpace = local;
        settings.mPoint1 = point_a;
        settings.mPoint2 = point_b;
        settings.mHingeAxis1 = axis(desc.a.axis);
        settings.mHingeAxis2 = axis(desc.b.axis);
        settings.mNormalAxis1 = settings.mHingeAxis1.GetNormalizedPerpendicular();
        settings.mNormalAxis2 =
            JPH::Quat::sFromTo(rotation_b_inverse * (rotation_a * settings.mHingeAxis1), settings.mHingeAxis2) *
            (rotation_b_inverse * (rotation_a * settings.mNormalAxis1));
        if (desc.has_angular_limit != 0) {
            entry.reference = std::clamp(0.0f, desc.minimum, desc.maximum);
            settings.mNormalAxis2 =
                JPH::Quat::sRotation(settings.mHingeAxis2, -entry.reference) * settings.mNormalAxis2;
            settings.mLimitsMin = std::max(-JPH::JPH_PI, desc.minimum - entry.reference);
            settings.mLimitsMax = std::min(JPH::JPH_PI, desc.maximum - entry.reference);
            settings.mLimitsSpringSettings = {JPH::ESpringMode::FrequencyAndDamping, std::max(60.0f, entry.frequency),
                                              entry.damping};
        }
        settings.mMotorSettings.SetTorqueLimit(entry.max_force);
        return create_joint(settings, a, b, entry);
    }
    case KHAOZ_CONSTRAINT_SLIDER: {
        entry.reference = std::clamp(0.0f, desc.minimum, desc.maximum);
        if (desc.drive == KHAOZ_DRIVE_SLIDER_POSITION)
            entry.target = std::clamp(entry.target, desc.minimum, desc.maximum);
        if (has_spring_tuning(desc))
            return build_spring_joint(a, b, point_a, point_b, desc, entry, spring);
        JPH::SliderConstraintSettings settings;
        settings.mSpace = local;
        settings.mSliderAxis1 = axis(desc.a.axis);
        settings.mSliderAxis2 = rotation_b_inverse * (rotation_a * settings.mSliderAxis1);
        settings.mNormalAxis1 = settings.mSliderAxis1.GetNormalizedPerpendicular();
        settings.mNormalAxis2 = rotation_b_inverse * (rotation_a * settings.mNormalAxis1);
        settings.mPoint1 = point_a + settings.mSliderAxis1 * entry.reference;
        settings.mPoint2 = point_b;
        settings.mLimitsMin = desc.minimum - entry.reference;
        settings.mLimitsMax = desc.maximum - entry.reference;
        settings.mLimitsSpringSettings = spring;
        settings.mMotorSettings.SetForceLimit(entry.max_force);
        return create_joint(settings, a, b, entry);
    }
    case KHAOZ_CONSTRAINT_DISTANCE: {
        JPH::DistanceConstraintSettings settings;
        settings.mSpace = local;
        settings.mPoint1 = point_a;
        settings.mPoint2 = point_b;
        settings.mMinDistance = std::max(0.0f, desc.minimum);
        settings.mMaxDistance = std::max(settings.mMinDistance, desc.maximum);
        settings.mLimitsSpringSettings = spring;
        return create_joint(settings, a, b, entry);
    }
    case KHAOZ_CONSTRAINT_WELD:
        return build_spring_joint(a, b, point_a,
                                  b.GetInverseCenterOfMassTransform() * (a.GetCenterOfMassTransform() * point_a), desc,
                                  entry, spring);
    default:
        return nullptr;
    }
}

float servo_speed(float dt, const ConstraintEntry& entry, float error) {
    const auto rate = 2 * JPH::JPH_PI * entry.frequency / entry.damping;
    const auto gain = rate / (1.0f + 2.0f * rate * dt);
    return std::clamp(error * gain, -entry.max_speed, entry.max_speed);
}

float spring_slider_position(const JPH::SixDOFConstraint& joint) {
    const auto& a = *joint.GetBody1();
    const auto& b = *joint.GetBody2();
    const auto frame_a = joint.GetConstraintToBody1Matrix();
    const auto offset_a = a.GetRotation() * frame_a.GetTranslation();
    const auto offset_b = b.GetRotation() * joint.GetConstraintToBody2Matrix().GetTranslation();
    const auto separation = JPH::Vec3(b.GetCenterOfMassPosition() - a.GetCenterOfMassPosition()) + offset_b - offset_a;
    return separation.Dot(a.GetRotation() * frame_a.GetColumn3(0));
}

void update_spring_drive(JPH::SixDOFConstraint& joint, const ConstraintEntry& entry, float dt) {
    if (entry.drive == KHAOZ_DRIVE_HINGE_VELOCITY || entry.drive == KHAOZ_DRIVE_HINGE_ANGLE) {
        float speed = -entry.target;
        if (entry.drive == KHAOZ_DRIVE_HINGE_ANGLE) {
            const auto axis = JPH::Vec3::sAxisX();
            const auto twist = joint.GetRotationInConstraintSpace().GetTwist(axis).GetRotationAngle(axis);
            const auto error = std::remainder(entry.target - twist, 2 * JPH::JPH_PI);
            speed = servo_speed(dt, entry, error);
        }
        joint.SetTargetAngularVelocityCS(JPH::Vec3(speed, 0, 0));
        return;
    }

    float speed = entry.target;
    if (entry.drive == KHAOZ_DRIVE_SLIDER_POSITION)
        speed = servo_speed(dt, entry, entry.target - entry.reference - spring_slider_position(joint));
    joint.SetTargetVelocityCS(JPH::Vec3(speed, 0, 0));
}

float inverse_mass_at(const JPH::Body& body, JPH::Vec3Arg offset, JPH::Vec3Arg direction) {
    if (!body.IsDynamic())
        return 0;
    const auto angular = offset.Cross(direction);
    return body.GetMotionProperties()->GetInverseMass() + angular.Dot(body.GetInverseInertia().Multiply3x3(angular));
}

void drive_distance(ConstraintEntry& entry, float dt) {
    auto& joint = *entry.joint;
    auto& a = *joint.GetBody1();
    auto& b = *joint.GetBody2();
    const auto point_a = a.GetCenterOfMassTransform() * joint.GetConstraintToBody1Matrix().GetTranslation();
    const auto point_b = b.GetCenterOfMassTransform() * joint.GetConstraintToBody2Matrix().GetTranslation();
    const auto delta = point_b - point_a;
    const auto distance = delta.Length();
    // Coincident anchors have no separation direction, so start along a fixed world axis.
    const auto direction = distance > 0 ? delta / distance : JPH::Vec3::sAxisX();
    const auto relative = direction.Dot(b.GetPointVelocity(point_b) - a.GetPointVelocity(point_a));
    const auto mass = inverse_mass_at(a, point_a - a.GetCenterOfMassPosition(), direction) +
                      inverse_mass_at(b, point_b - b.GetCenterOfMassPosition(), direction);
    const auto force_step = entry.max_force * dt;
    const auto desired = servo_speed(dt, entry, std::max(0.0f, entry.target) - distance);
    const auto impulse = direction * std::clamp((desired - relative) / mass, -force_step, force_step);
    if (a.IsDynamic())
        a.AddImpulse(-impulse, point_a);
    if (b.IsDynamic())
        b.AddImpulse(impulse, point_b);
}

} // namespace

khaoz_status prepare_constraint(JPH::BodyInterface& bodies, JPH::Body* a, JPH::Body* b,
                                const khaoz_constraint_desc& desc, ConstraintEntry& entry,
                                khaoz_operation_error& error) {
    const FpScope fp;
    if (!valid_constraint(desc))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (desc.kind > KHAOZ_CONSTRAINT_WELD)
        return KHAOZ_ERROR_UNSUPPORTED;
    if (desc.kind == KHAOZ_CONSTRAINT_HINGE && has_effective_angular_stop(desc) && has_spring_tuning(desc)) {
        error.reason = KHAOZ_DYNAMICS_REFUSAL_UNSUPPORTED_SPRING_TUNING;
        return KHAOZ_ERROR_UNSUPPORTED;
    }
    if (!a || !b) {
        const auto& end = a ? desc.b : desc.a;
        if (!valid_pose(end.world_pose))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const JPH::BodyCreationSettings settings(new JPH::EmptyShape(), to_vec(end.world_pose.position),
                                                 to_quat(end.world_pose.orientation).Normalized(),
                                                 JPH::EMotionType::Static, static_layer);
        entry.anchor = UnassignedBody(bodies.CreateBodyWithoutID(settings), {&bodies});
        if (!entry.anchor)
            return KHAOZ_ERROR_OUT_OF_MEMORY;
        (a ? b : a) = entry.anchor.get();
    }
    if (!a->IsDynamic() && !b->IsDynamic())
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    entry.logical_id = desc.logical_id;
    entry.body_a = desc.a.body;
    entry.body_b = desc.b.body;
    entry.kind = desc.kind;
    entry.drive = desc.drive;
    entry.target = desc.target;
    entry.max_speed = desc.max_speed > 0 ? desc.max_speed : 2.0f;
    entry.max_force = desc.max_force > 0 ? desc.max_force : 2000.0f;
    entry.frequency = desc.stiffness > 0 ? desc.stiffness : 30.0f;
    entry.damping = desc.damping_ratio > 0 ? desc.damping_ratio : 1.0f;
    entry.joint = build_joint(*a, *b, desc, entry);
    return entry.joint ? KHAOZ_OK : KHAOZ_ERROR_UNSUPPORTED;
}

void wake_constraint(JPH::BodyInterface& bodies, const ConstraintEntry& entry) {
    for (auto* body : {entry.joint->GetBody1(), entry.joint->GetBody2()})
        if (body->IsDynamic())
            bodies.ActivateBody(body->GetID());
}

World::~World() {
    constraints_.for_each([this](const auto& entry) {
        if (entry && entry->joint)
            physics_.RemoveConstraint(entry->joint.GetPtr());
    });
}

void World::remove_constraint(const ConstraintEntry& entry) {
    physics_.RemoveConstraint(entry.joint.GetPtr());
    constraints_.erase(entry.token);
}

void World::remove_body_constraints(khaoz_token body) {
    constraints_.for_each([&](const auto& entry) {
        if (entry->body_a == body || entry->body_b == body)
            remove_constraint(*entry);
    });
}

void World::update_drives(float dt) {
    const FpScope fp;
    constraints_.for_each([dt](const auto& item) {
        auto& entry = *item;
        if (entry.drive == KHAOZ_DRIVE_NONE)
            return;
        if (entry.joint->GetSubType() == JPH::EConstraintSubType::SixDOF) {
            update_spring_drive(static_cast<JPH::SixDOFConstraint&>(*entry.joint), entry, dt);
            return;
        }
        switch (entry.drive) {
        case KHAOZ_DRIVE_HINGE_VELOCITY:
        case KHAOZ_DRIVE_HINGE_ANGLE: {
            auto& hinge = static_cast<JPH::HingeConstraint&>(*entry.joint);
            const auto error =
                std::remainder(entry.target - entry.reference - hinge.GetCurrentAngle(), 2 * JPH::JPH_PI);
            hinge.SetMotorState(JPH::EMotorState::Velocity);
            hinge.SetTargetAngularVelocity(entry.drive == KHAOZ_DRIVE_HINGE_ANGLE ? servo_speed(dt, entry, error)
                                                                                  : -entry.target);
            break;
        }
        case KHAOZ_DRIVE_SLIDER_VELOCITY:
        case KHAOZ_DRIVE_SLIDER_POSITION: {
            auto& slider = static_cast<JPH::SliderConstraint&>(*entry.joint);
            slider.SetMotorState(JPH::EMotorState::Velocity);
            slider.SetTargetVelocity(
                entry.drive == KHAOZ_DRIVE_SLIDER_POSITION
                    ? servo_speed(dt, entry, entry.target - entry.reference - slider.GetCurrentPosition())
                    : entry.target);
            break;
        }
        case KHAOZ_DRIVE_DISTANCE_LENGTH:
            if (entry.joint->IsActive())
                drive_distance(entry, dt);
            break;
        }
    });
}

} // namespace khaoz::physics
