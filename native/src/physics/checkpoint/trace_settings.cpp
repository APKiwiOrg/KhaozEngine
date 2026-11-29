#include "checkpoint_archive.hpp"
#include "physics/world/fp_scope.hpp"
#include "physics/world/world.hpp"

#include <Jolt/Physics/Body/Body.inl>
#include <Jolt/Physics/Constraints/DistanceConstraint.h>
#include <Jolt/Physics/Constraints/HingeConstraint.h>
#include <Jolt/Physics/Constraints/SliderConstraint.h>

#include <string>
#include <string_view>

namespace khaoz::physics {
namespace {

std::string indexed(std::string_view name, uint64_t id) { return std::string(name) + '[' + std::to_string(id) + ']'; }

class TraceFields {
  public:
    explicit TraceFields(CheckpointWriter& out, std::string prefix = {}) : out_(out), prefix_(std::move(prefix)) {}

    TraceFields group(std::string_view name) const { return TraceFields(out_, path(name)); }

    void bits(std::string_view name, uint64_t value) const {
        const auto field = path(name);
        out_.count(field.size());
        for (const auto ch : field)
            out_(uint8_t(ch));
        out_(value);
    }

    void real(std::string_view name, float value) const { bits(name, std::bit_cast<uint32_t>(value)); }

    void vector(std::string_view name, khaoz_vec3 value) const {
        const auto fields = group(name);
        fields.real("x", value.x);
        fields.real("y", value.y);
        fields.real("z", value.z);
    }

    void vector(std::string_view name, JPH::Vec3Arg value) const { vector(name, from_vec(value)); }

    void rotation(std::string_view name, khaoz_quat value) const {
        const auto fields = group(name);
        fields.real("x", value.x);
        fields.real("y", value.y);
        fields.real("z", value.z);
        fields.real("w", value.w);
    }

    void pose(const khaoz_pose& value) const {
        vector("position", value.position);
        rotation("rotation", value.orientation);
    }

    void frame(const JPH::Mat44& value) const {
        vector("x", value.GetColumn3(0));
        vector("y", value.GetColumn3(1));
        vector("z", value.GetColumn3(2));
        vector("translation", value.GetTranslation());
    }

  private:
    std::string path(std::string_view name) const {
        return prefix_.empty() ? std::string(name) : prefix_ + '.' + std::string(name);
    }

    CheckpointWriter& out_;
    std::string prefix_;
};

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
    trace.bits("allowedDofs", uint32_t(motion.GetAllowedDOFs()));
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
}

void trace_body(const TraceFields& trace, const BodyEntry& entry, const JPH::Body& body) {
    trace.bits("mobility", mobility(body));
    trace.bits("layerMask", entry.layer_mask);
    trace.bits("objectLayer", body.GetObjectLayer());
    trace.bits("sleeping", !body.IsActive());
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
    trace.rotation("rotation", from_quat(body.GetRotation()));
    if (!body.IsStatic())
        trace_motion(trace, body, *body.GetMotionProperties());
    trace_shape(trace.group("shape"), entry.shape.geometry->source);
}

void trace_spring(const TraceFields& trace, const JPH::SpringSettings& settings) {
    trace.bits("mode", uint32_t(settings.mMode));
    trace.real("frequencyOrStiffness", settings.mFrequency);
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
    trace.bits("motorState", uint32_t(joint.GetMotorState()));
    trace_spring(trace.group("limitSpring"), joint.GetLimitsSpringSettings());
    trace_motor(trace.group("motor"), joint.GetMotorSettings());
}

uint32_t constraint_kind(JPH::EConstraintSubType subtype) {
    switch (subtype) {
    case JPH::EConstraintSubType::Point:
        return KHAOZ_CONSTRAINT_BALL_SOCKET;
    case JPH::EConstraintSubType::Hinge:
        return KHAOZ_CONSTRAINT_HINGE;
    case JPH::EConstraintSubType::Slider:
        return KHAOZ_CONSTRAINT_SLIDER;
    case JPH::EConstraintSubType::Distance:
        return KHAOZ_CONSTRAINT_DISTANCE;
    case JPH::EConstraintSubType::Fixed:
        return KHAOZ_CONSTRAINT_WELD;
    default:
        throw std::logic_error("Unknown rigid constraint in the trace.");
    }
}

void trace_joint(const TraceFields& trace, const ConstraintEntry& entry) {
    const auto& joint = *entry.joint;
    const auto subtype = joint.GetSubType();
    trace.bits("kind", constraint_kind(subtype));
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
        break;
    }
    case JPH::EConstraintSubType::Slider: {
        const auto& slider = static_cast<const JPH::SliderConstraint&>(joint);
        trace_motor_joint(trace, slider);
        trace.real("maxFrictionForce", slider.GetMaxFrictionForce());
        trace.real("motorTargetVelocity", slider.GetTargetVelocity());
        trace.real("motorTargetPosition", slider.GetTargetPosition());
        break;
    }
    case JPH::EConstraintSubType::Distance: {
        const auto& distance = static_cast<const JPH::DistanceConstraint&>(joint);
        trace.real("minimum", distance.GetMinDistance());
        trace.real("maximum", distance.GetMaxDistance());
        trace_spring(trace.group("limitSpring"), distance.GetLimitsSpringSettings());
        break;
    }
    default:
        break;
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
    out(1u);
    const TraceFields fields(out);
    trace_world(fields.group("world"), physics_);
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
    }

    std::vector<const ConstraintEntry*> joints;
    constraints_.for_each([&](const auto& entry) { joints.push_back(entry.get()); });
    std::ranges::sort(joints, {}, &ConstraintEntry::logical_id);
    for (const auto* entry : joints)
        trace_joint(fields.group(indexed("constraint", entry->logical_id)).group("solver"), *entry);

    if (out.bytes().size() > UINT32_MAX)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    return copy_records(out.bytes(), dst, cap, counts);
}

} // namespace khaoz::physics
