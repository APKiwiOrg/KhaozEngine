#include "wearable_cloth.hpp"

#include "physics/world/fp_scope.hpp"

#include <Jolt/Physics/Body/Body.h>
#include <Jolt/Physics/SoftBody/SoftBodyManifold.h>

#include <algorithm>

namespace khaoz::physics {
namespace {

constexpr float max_correction = .001f;

JPH::Vec3 tangent(JPH::Vec3Arg v, JPH::Vec3Arg normal) { return v - v.Dot(normal) * normal; }

JPH::Vec3 limited(JPH::Vec3Arg v, float length) {
    return v.LengthSq() <= length * length ? v : length * v.NormalizedOr(JPH::Vec3::sZero());
}

} // namespace

JPH::SoftBodyValidateResult CosmeticContacts::OnSoftBodyContactValidate(const JPH::Body&, const JPH::Body& other,
                                                                        JPH::SoftBodyContactSettings& settings) {
    settings.mInvMassScale2 = 0.0f;
    settings.mInvInertiaScale2 = 0.0f;
    return other.IsRigidBody() ? JPH::SoftBodyValidateResult::AcceptContact
                               : JPH::SoftBodyValidateResult::RejectContact;
}

void CosmeticContacts::OnSoftBodyContactAdded(const JPH::Body& body, const JPH::SoftBodyManifold& manifold) {
    const FpScope fp;
    const auto match = std::ranges::find_if(cloth_, [&](const auto& entry) { return entry->body == body.GetID(); });
    if (match == cloth_.end())
        return;

    auto& cloth = **match;
    const auto transform = body.GetCenterOfMassTransform();
    auto& vertices = cloth.motion->GetVertices();
    for (size_t i = 0; i < vertices.size(); ++i) {
        auto& particle = vertices[i];
        if (particle.mInvMass == 0 || !manifold.HasContact(particle))
            continue;
        cloth.particle_witnesses[i] = {manifold.GetContactBodyID(particle),
                                       transform * manifold.GetLocalContactPoint(particle)};
        cloth.contacts[i] = {0,
                             from_vec(transform.Multiply3x3(-manifold.GetContactNormal(particle))),
                             from_vec(transform * particle.mPosition),
                             {},
                             {},
                             particle.mKhaozContactProjection * float(cloth.iterations)};
    }
}

void CosmeticContacts::capture_opening(const JPH::Body& body, khaoz_token token) {
    const auto id = body.GetID();
    if (rigid_motion_.size() <= id.GetIndex())
        rigid_motion_.resize(size_t(id.GetIndex()) + 1);
    auto& frame = rigid_motion_[id.GetIndex()];
    frame = {id, token, JPH::Mat44::sIdentity()};
    if (!body.IsStatic()) {
        frame.closing_to_opening = body.GetWorldTransform();
        moving_colliders_.push_back(id);
    }
}

void CosmeticContacts::finish_motion(const JPH::BodyInterface& bodies) {
    const ClothCostPhaseScope contact(ClothCostPhase::contact);
    const FpScope fp;
    for (const auto id : moving_colliders_) {
        auto& frame = rigid_motion_[id.GetIndex()];
        frame.closing_to_opening =
            frame.closing_to_opening * bodies.GetWorldTransform(id).InversedRotationTranslation();
    }
}

bool CosmeticContacts::apply_friction(WearableCloth& cloth, JPH::Body& body) const {
    const ClothCostPhaseScope contact(ClothCostPhase::contact);
    const FpScope fp;
    bool moved = false;
    const auto transform = body.GetCenterOfMassTransform();
    const auto inverse = transform.InversedRotationTranslation();
    auto& vertices = cloth.motion->GetVertices();
    for (size_t i = 0; i < vertices.size(); ++i) {
        auto& contact = cloth.contacts[i];
        const float load = contact.normal_response;
        if (load == 0)
            continue;
        const auto& witness = cloth.particle_witnesses[i];
        const auto support =
            std::ranges::find_if(cloth.support_motion, [&](const auto& row) { return row.id == witness.collider; });
        const auto& frame =
            support == cloth.support_motion.end() ? rigid_motion_[witness.collider.GetIndex()] : *support;
        contact.support = frame.token;
        if (cloth.static_friction == 0)
            continue;
        auto& particle = vertices[i];
        const auto normal = inverse.Multiply3x3(to_vec(contact.normal));
        const auto opening = inverse * to_vec(cloth.solver_opening[i]);
        const auto prior_motion = cloth.prior_velocity[i] * cloth_tick_seconds;
        const auto stock_delta = particle.mPosition - opening;
        const auto motion =
            tangent(inverse.Multiply3x3(witness.point - frame.closing_to_opening * witness.point), normal);
        const auto relative = tangent(prior_motion - motion, normal);
        const auto actual = tangent(stock_delta, normal);
        const bool sticks = relative.LengthSq() <= JPH::Square(cloth.static_friction * load);
        const auto requested =
            limited(sticks ? motion - actual : -limited(relative, cloth.kinetic_friction * load), max_correction);
        const auto proposed = particle.mPosition + requested;
        const auto bounded = cloth.bound_to_skin(i, proposed);
        auto correction = requested;
        float kept = 1;
        if (bounded != proposed) {
            const bool valid = cloth.within_skin(i, particle.mPosition) && cloth.within_skin(i, bounded);
            correction = valid ? bounded - particle.mPosition : JPH::Vec3::sZero();
            const float asked = requested.LengthSq();
            kept = asked > 0 ? std::clamp(correction.Dot(requested) / asked, 0.0f, 1.0f) : 0.0f;
        }
        const auto sticking =
            limited(motion - tangent(particle.mVelocity * cloth_tick_seconds, normal), max_correction);
        const auto velocity_delta = kept * (sticks ? sticking : requested) / cloth_tick_seconds;
        moved |= correction != JPH::Vec3::sZero() || velocity_delta != JPH::Vec3::sZero();
        particle.mPosition += correction;
        particle.mVelocity += velocity_delta;
        contact.friction_delta = from_vec(transform.Multiply3x3(correction));
        contact.friction_velocity_delta = from_vec(transform.Multiply3x3(velocity_delta));
    }
    return moved;
}

} // namespace khaoz::physics
