#include "wearable_cloth.hpp"

#include "physics/world/fp_scope.hpp"

#include <Jolt/Physics/Body/Body.h>
#include <Jolt/Physics/SoftBody/SoftBodyManifold.h>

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
    if (match == cloth_.end() || (*match)->static_friction == 0)
        return;

    auto& cloth = **match;
    const auto transform = body.GetCenterOfMassTransform();
    const auto inverse = transform.InversedRotationTranslation();
    auto& vertices = cloth.motion->GetVertices();
    for (size_t i = 0; i < vertices.size(); ++i) {
        auto& particle = vertices[i];
        if (particle.mInvMass == 0 || !manifold.HasContact(particle))
            continue;
        const auto rigid = manifold.GetContactBodyID(particle);
        const auto support =
            std::ranges::find_if(cloth.support_motion, [&](const auto& row) { return row.id == rigid; });
        if (support == cloth.support_motion.end())
            continue;

        const auto point = transform * manifold.GetLocalContactPoint(particle);
        const auto normal = -manifold.GetContactNormal(particle);
        const auto motion = tangent(inverse.Multiply3x3(point - support->closing_to_opening * point), normal);
        if (motion.LengthSq() <= 1e-16f)
            continue;
        const auto acceleration = std::max(0.0f, -inverse.Multiply3x3(physics_.GetGravity()).Dot(normal));
        const auto prior_motion = cloth.prior_velocity[i] * cloth_tick_seconds;
        const auto relative = tangent(prior_motion - motion, normal);
        const auto load = acceleration * cloth_tick_seconds * cloth_tick_seconds;
        const auto actual = tangent(particle.mPosition - inverse * to_vec(cloth.accepted[i].current), normal);
        // Jolt uses the static-frame friction branch for kinematic body contacts.
        const bool sticks = relative.LengthSq() <= JPH::Square(cloth.static_friction * load);
        const auto correction = sticks ? motion - actual : -limited(relative, cloth.kinetic_friction * load);
        particle.mPosition += limited(correction, max_correction);
        if (sticks)
            particle.mVelocity += motion / cloth_tick_seconds - tangent(particle.mVelocity, normal);
        else
            particle.mVelocity += correction / cloth_tick_seconds;
    }
}

} // namespace khaoz::physics
