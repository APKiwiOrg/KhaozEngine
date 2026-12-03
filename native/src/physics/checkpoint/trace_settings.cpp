#include "physics/world/fp_scope.hpp"
#include "physics/world/world.hpp"
#include "trace_fields.hpp"

#include <array>

#include <Jolt/Core/HashCombine.h>
#include <Jolt/Physics/Body/Body.inl>
#include <Jolt/Physics/Constraints/DistanceConstraint.h>
#include <Jolt/Physics/Constraints/HingeConstraint.h>
#include <Jolt/Physics/Constraints/SixDOFConstraint.h>
#include <Jolt/Physics/Constraints/SliderConstraint.h>

#include <string>
#include <string_view>

namespace khaoz::physics {
namespace {

void trace_shape(const TraceFields& trace, const AuthoredShape& shape) {
    trace.bits("leafCount", shape.leaves.size());
    trace.bits("vertexCount", shape.vertices.size());
    trace.bits("indexCount", shape.indices.size());
    for (size_t i = 0; i < shape.leaves.size(); ++i) {
        const auto fields = trace.group(indexed("leaf", i));
        const auto& leaf = shape.leaves[i];
        fields.bits("kind", leaf.kind);
        fields.bits("firstVertex", leaf.first_vertex);
        fields.bits("vertexCount", leaf.vertex_count);
        fields.bits("firstIndex", leaf.first_index);
        fields.bits("indexCount", leaf.index_count);
        fields.pose(leaf.pose);
        fields.vector("parameters", leaf.parameters);
    }
    for (size_t i = 0; i < shape.vertices.size(); ++i)
        trace.vector(indexed("vertex", i), shape.vertices[i]);
    for (size_t i = 0; i < shape.indices.size(); ++i)
        trace.bits(indexed("index", i), shape.indices[i]);
}

void trace_motion(const TraceFields& trace, const JPH::Body& body, const JPH::MotionProperties& motion) {
    trace.vector("linearVelocity", motion.GetLinearVelocity());
    trace.vector("angularVelocity", motion.GetAngularVelocity());
    trace.bits("linearCast", motion.GetMotionQuality() == JPH::EMotionQuality::LinearCast);
    const auto dofs = trace.group("allowedDofs");
    const auto allowed = [&](JPH::EAllowedDOFs flag) {
        return (motion.GetAllowedDOFs() & flag) != JPH::EAllowedDOFs::None;
    };
    dofs.bits("translateX", allowed(JPH::EAllowedDOFs::TranslationX));
    dofs.bits("translateY", allowed(JPH::EAllowedDOFs::TranslationY));
    dofs.bits("translateZ", allowed(JPH::EAllowedDOFs::TranslationZ));
    dofs.bits("rotateX", allowed(JPH::EAllowedDOFs::RotationX));
    dofs.bits("rotateY", allowed(JPH::EAllowedDOFs::RotationY));
    dofs.bits("rotateZ", allowed(JPH::EAllowedDOFs::RotationZ));
    trace.bits("allowSleeping", motion.GetAllowSleeping());
    trace.real("linearDamping", motion.GetLinearDamping());
    trace.real("angularDamping", motion.GetAngularDamping());
    trace.real("maxLinearVelocity", motion.GetMaxLinearVelocity());
    trace.real("maxAngularVelocity", motion.GetMaxAngularVelocity());
    trace.real("gravityFactor", motion.GetGravityFactor());
    trace.bits("velocityStepsOverride", motion.GetNumVelocityStepsOverride());
    trace.bits("positionStepsOverride", motion.GetNumPositionStepsOverride());
    if (body.IsDynamic()) {
        trace.real("inverseMass", motion.GetInverseMass());
        trace.vector("inverseInertia", motion.GetInverseInertiaDiagonal());
        trace.rotation("inertiaRotation", from_quat(motion.GetInertiaRotation()));
        trace.vector("force", motion.GetAccumulatedForce());
        trace.vector("torque", motion.GetAccumulatedTorque());
    }
    trace_sleep(trace.group("sleep"), motion);
}

void trace_body(const TraceFields& trace, const BodyEntry& entry, const JPH::Body& body) {
    const uint32_t native_id = body.GetID().GetIndexAndSequenceNumber();
    trace.bits("nativeIdDigest", JPH::HashBytes(&native_id, JPH::uint(sizeof(native_id))));
    trace.bits("mobility", mobility(body));
    trace.bits("layerMask", entry.layer_mask);
    trace.bits("objectLayer", body.GetObjectLayer());
    trace.bits("sleeping", !body.IsActive());
    trace.bits("inBroadPhase", body.IsInBroadPhase());
    trace.bits("contactCacheInvalid", body.IsCollisionCacheInvalid());
    trace.real("mass", entry.mass);
    trace.real("friction", body.GetFriction());
    trace.real("restitution", body.GetRestitution());
    trace.real("sleepThreshold", entry.sleep_threshold);
    trace.bits("sensor", body.IsSensor());
    trace.bits("collideKinematicVsNonDynamic", body.GetCollideKinematicVsNonDynamic());
    trace.bits("useManifoldReduction", body.GetUseManifoldReduction());
    trace.bits("applyGyroscopicForce", body.GetApplyGyroscopicForce());
    trace.bits("enhancedInternalEdgeRemoval", body.GetEnhancedInternalEdgeRemoval());
    trace.vector("centerOfMass", body.GetCenterOfMassPosition());
    trace.vector("shapeCenterOfMass", body.GetShape()->GetCenterOfMass());
    const auto& bounds = body.GetWorldSpaceBounds();
    trace.vector("boundsMinimum", bounds.mMin);
    trace.vector("boundsMaximum", bounds.mMax);
    trace.rotation("rotation", from_quat(body.GetRotation()));
    if (!body.IsStatic())
        trace_motion(trace, body, *body.GetMotionProperties());
    trace_shape(trace.group("shape"), entry.shape.geometry->source);
}

void trace_spring(const TraceFields& trace, const JPH::SpringSettings& settings) {
    const bool frequency = settings.mMode == JPH::ESpringMode::FrequencyAndDamping;
    trace.bits("frequencyMode", frequency);
    trace.bits("massNormalized", settings.mMode == JPH::ESpringMode::MassNormalizedStiffnessAndDamping);
    trace.real("frequencyOrStiffness", frequency ? settings.mFrequency : settings.mStiffness);
    trace.real("damping", settings.mDamping);
}

void trace_motor(const TraceFields& trace, const JPH::MotorSettings& settings) {
    trace_spring(trace.group("spring"), settings.mSpringSettings);
    trace.real("minForce", settings.mMinForceLimit);
    trace.real("maxForce", settings.mMaxForceLimit);
    trace.real("minTorque", settings.mMinTorqueLimit);
    trace.real("maxTorque", settings.mMaxTorqueLimit);
}

template <class Joint> void trace_motor_joint(const TraceFields& trace, const Joint& joint) {
    trace.bits("hasLimits", joint.HasLimits());
    trace.real("minimum", joint.GetLimitsMin());
    trace.real("maximum", joint.GetLimitsMax());
    trace.real("motorLambda", joint.GetTotalLambdaMotor());
    trace_spring(trace.group("limitSpring"), joint.GetLimitsSpringSettings());
    const auto motor = trace.group("motor");
    motor.bits("velocityEnabled", JPH::IsVelocityMotor(joint.GetMotorState()));
    motor.bits("positionEnabled", JPH::IsPositionMotor(joint.GetMotorState()));
    trace_motor(motor, joint.GetMotorSettings());
}

void trace_spring_joint(const TraceFields& trace, const JPH::SixDOFConstraint& joint) {
    constexpr std::array<std::string_view, 6> names{"translationX", "translationY", "translationZ",
                                                    "rotationX",    "rotationY",    "rotationZ"};
    using Axis = JPH::SixDOFConstraintSettings::EAxis;
    for (int i = 0; i < Axis::Num; ++i) {
        const auto axis = static_cast<Axis>(i);
        const auto row = trace.group(names[size_t(i)]);
        row.bits("fixed", joint.IsFixedAxis(axis));
        row.bits("free", joint.IsFreeAxis(axis));
        row.real("minimum", joint.GetLimitsMin(axis));
        row.real("maximum", joint.GetLimitsMax(axis));
        row.real("maxFriction", joint.GetMaxFriction(axis));
        if (axis < Axis::NumTranslation)
            trace_spring(row.group("limitSpring"), joint.GetLimitsSpringSettings(axis));
        const auto motor = row.group("motor");
        motor.bits("velocityEnabled", JPH::IsVelocityMotor(joint.GetMotorState(axis)));
        motor.bits("positionEnabled", JPH::IsPositionMotor(joint.GetMotorState(axis)));
        trace_motor(motor, joint.GetMotorSettings(axis));
    }
    trace.vector("motorTargetVelocity", joint.GetTargetVelocityCS());
    trace.vector("motorTargetAngularVelocity", joint.GetTargetAngularVelocityCS());
    trace.vector("motorTargetPosition", joint.GetTargetPositionCS());
    trace.rotation("motorTargetOrientation", from_quat(joint.GetTargetOrientationCS()));
    trace.vector("positionLambda", joint.GetTotalLambdaPosition());
    trace.vector("rotationLambda", joint.GetTotalLambdaRotation());
    trace.vector("translationMotorLambda", joint.GetTotalLambdaMotorTranslation());
    trace.vector("rotationMotorLambda", joint.GetTotalLambdaMotorRotation());
}

void trace_joint(const TraceFields& trace, const ConstraintEntry& entry) {
    const auto& joint = *entry.joint;
    const auto subtype = joint.GetSubType();
    trace.bits("kind", entry.kind);
    trace.bits("bodyA", joint.GetBody1()->GetUserData());
    trace.bits("bodyB", joint.GetBody2()->GetUserData());
    if (entry.anchor)
        trace.group("anchor").pose({from_vec(entry.anchor->GetPosition()), from_quat(entry.anchor->GetRotation())});
    trace.group("frameA").frame(joint.GetConstraintToBody1Matrix());
    trace.group("frameB").frame(joint.GetConstraintToBody2Matrix());
    trace.bits("enabled", joint.GetEnabled());
    trace.bits("priority", joint.GetConstraintPriority());
    trace.bits("velocityStepsOverride", joint.GetNumVelocityStepsOverride());
    trace.bits("positionStepsOverride", joint.GetNumPositionStepsOverride());
    trace.bits("drive", entry.drive);
    trace.real("target", entry.target);
    trace.real("reference", entry.reference);
    trace.real("maxSpeed", entry.max_speed);
    trace.real("maxForce", entry.max_force);
    trace.real("frequency", entry.frequency);
    trace.real("damping", entry.damping);

    switch (subtype) {
    case JPH::EConstraintSubType::Hinge: {
        const auto& hinge = static_cast<const JPH::HingeConstraint&>(joint);
        trace_motor_joint(trace, hinge);
        trace.real("maxFrictionTorque", hinge.GetMaxFrictionTorque());
        trace.real("motorTargetVelocity", hinge.GetTargetAngularVelocity());
        trace.real("motorTargetPosition", hinge.GetTargetAngle());
        trace.vector("positionLambda", hinge.GetTotalLambdaPosition());
        const auto rotation = hinge.GetTotalLambdaRotation();
        trace.real("rotationLambda.x", rotation[0]);
        trace.real("rotationLambda.y", rotation[1]);
        trace.real("limitLambda", hinge.GetTotalLambdaRotationLimits());
        break;
    }
    case JPH::EConstraintSubType::Slider: {
        const auto& slider = static_cast<const JPH::SliderConstraint&>(joint);
        trace_motor_joint(trace, slider);
        trace.real("maxFrictionForce", slider.GetMaxFrictionForce());
        trace.real("motorTargetVelocity", slider.GetTargetVelocity());
        trace.real("motorTargetPosition", slider.GetTargetPosition());
        const auto position = slider.GetTotalLambdaPosition();
        trace.real("positionLambda.x", position[0]);
        trace.real("positionLambda.y", position[1]);
        trace.vector("rotationLambda", slider.GetTotalLambdaRotation());
        trace.real("limitLambda", slider.GetTotalLambdaPositionLimits());
        break;
    }
    case JPH::EConstraintSubType::Distance: {
        const auto& distance = static_cast<const JPH::DistanceConstraint&>(joint);
        trace.real("minimum", distance.GetMinDistance());
        trace.real("maximum", distance.GetMaxDistance());
        trace_spring(trace.group("limitSpring"), distance.GetLimitsSpringSettings());
        trace.real("positionLambda", distance.GetTotalLambdaPosition());
        trace.vector("retainedNormal", distance.GetWorldSpaceNormal());
        break;
    }
    case JPH::EConstraintSubType::SixDOF:
        trace_spring_joint(trace, static_cast<const JPH::SixDOFConstraint&>(joint));
        break;
    default:
        throw std::logic_error("Unknown rigid constraint in the trace.");
    }
}

void trace_world(const TraceFields& trace, const JPH::PhysicsSystem& physics) {
    CheckpointRecorder recorder;
    physics.SaveState(recorder, JPH::EStateRecorderState::Global);
    CheckpointReader global(recorder.bytes());
    // Jolt's global recorder starts with its section tag and previous collision step size.
    uint8_t section;
    float previous_step;
    global(section, previous_step);
    if (section != uint8_t(JPH::EStateRecorderState::Global))
        throw std::logic_error("Unknown global solver state in the trace.");
    trace.real("previousStepDeltaTime", previous_step);
    trace.vector("gravity", physics.GetGravity());
    const auto& settings = physics.GetPhysicsSettings();
    trace.bits("velocitySteps", settings.mNumVelocitySteps);
    trace.bits("positionSteps", settings.mNumPositionSteps);
    trace.real("baumgarte", settings.mBaumgarte);
    trace.real("speculativeContactDistance", settings.mSpeculativeContactDistance);
    trace.real("penetrationSlop", settings.mPenetrationSlop);
    trace.real("linearCastThreshold", settings.mLinearCastThreshold);
    trace.real("linearCastMaxPenetration", settings.mLinearCastMaxPenetration);
    trace.real("manifoldTolerance", settings.mManifoldTolerance);
    trace.real("maxPenetrationDistance", settings.mMaxPenetrationDistance);
    trace.real("bodyPairCacheMaxDeltaPositionSq", settings.mBodyPairCacheMaxDeltaPositionSq);
    trace.real("bodyPairCacheCosMaxDeltaRotationDiv2", settings.mBodyPairCacheCosMaxDeltaRotationDiv2);
    trace.real("contactNormalCosMaxDeltaRotation", settings.mContactNormalCosMaxDeltaRotation);
    trace.real("contactPointPreserveLambdaMaxDistSq", settings.mContactPointPreserveLambdaMaxDistSq);
    trace.real("internalEdgeRemovalVertexToleranceSq", settings.mInternalEdgeRemovalVertexToleranceSq);
    trace.real("minVelocityForRestitution", settings.mMinVelocityForRestitution);
    trace.real("timeBeforeSleep", settings.mTimeBeforeSleep);
    trace.real("pointVelocitySleepThreshold", settings.mPointVelocitySleepThreshold);
    trace.bits("constraintWarmStart", settings.mConstraintWarmStart);
    trace.bits("useBodyPairContactCache", settings.mUseBodyPairContactCache);
    trace.bits("useManifoldReduction", settings.mUseManifoldReduction);
    trace.bits("allowSleeping", settings.mAllowSleeping);
    trace.bits("checkActiveEdges", settings.mCheckActiveEdges);
}

} // namespace

khaoz_status World::read_trace_settings(uint8_t* dst, uint32_t cap, khaoz_counts& counts) const {
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (pending_.id != 0)
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    const FpScope fp;
    CheckpointWriter out;
    out(KHAOZ_TRACE_SCHEMA_VERSION);
    const TraceFields fields(out);
    trace_world(fields.group("world"), physics_);
    std::unordered_map<uint32_t, const BodyEntry*> live_bodies;
    live_bodies.reserve(logical_ids_.size());
    std::vector<uint64_t> ids;
    ids.reserve(logical_ids_.size());
    for (const auto& entry : logical_ids_)
        ids.push_back(entry.first);
    std::ranges::sort(ids);
    for (uint64_t id : ids) {
        const auto* entry = find_body(id);
        const JPH::BodyLockRead lock(physics_.GetBodyLockInterface(), entry->id);
        if (!lock.SucceededAndIsInBroadPhase())
            return KHAOZ_ERROR_INTERNAL;
        trace_body(fields.group(indexed("body", id)).group("solver"), *entry, lock.GetBody());
        live_bodies.emplace(entry->id.GetIndexAndSequenceNumber(), entry);
    }
    std::vector<std::pair<uint32_t, uint64_t>> body_order;
    body_order.reserve(live_bodies.size());
    for (const auto& [id, entry] : live_bodies)
        body_order.emplace_back(id, entry->logical_id);
    std::ranges::sort(body_order);
    for (size_t i = 0; i < body_order.size(); ++i)
        fields.group("solverOrder").bits(indexed("body", i), body_order[i].second);

    trace_contact_cache(fields.group("contactCache"), physics_, live_bodies);
    for (const auto& path : completed_.solved_contacts())
        fields.group("solveOrder").bits(path, 1);

    std::vector<const ConstraintEntry*> joints;
    std::unordered_map<const JPH::Constraint*, uint64_t> joint_ids;
    constraints_.for_each([&](const auto& entry) {
        joints.push_back(entry.get());
        joint_ids.emplace(entry->joint.GetPtr(), entry->logical_id);
    });
    size_t joint_index = 0;
    for (const auto& joint : physics_.GetConstraints()) {
        const auto id = joint_ids.find(joint.GetPtr());
        if (id != joint_ids.end())
            fields.group("solverOrder").bits(indexed("constraint", joint_index++), id->second);
    }
    std::ranges::sort(joints, {}, &ConstraintEntry::logical_id);
    for (const auto* entry : joints)
        trace_joint(fields.group(indexed("constraint", entry->logical_id)).group("solver"), *entry);

    if (out.bytes().size() > UINT32_MAX)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    return copy_records(out.bytes(), dst, cap, counts);
}

} // namespace khaoz::physics
