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
    if (match == cloth_.end())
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
        const auto normal = -manifold.GetContactNormal(particle);
        const auto gravity = inverse.Multiply3x3(physics_.GetGravity());
        const auto opening = inverse * to_vec(cloth.accepted[i].current);
        const auto prior_motion = cloth.prior_velocity[i] * cloth_tick_seconds;
        const auto ballistic =
            prior_motion + (0.5f * (1 + 1.0f / float(cloth.iterations)) * JPH::Square(cloth_tick_seconds)) * gravity;
        const auto stock_delta = particle.mPosition - opening;
        const auto load = std::max(0.0f, (stock_delta - ballistic).Dot(normal));
        auto& contact = cloth.contacts[i];
        contact = {support == cloth.support_motion.end() ? khaoz_token(0) : support->token,
                   from_vec(transform.Multiply3x3(normal)),
                   from_vec(transform * particle.mPosition),
                   {},
                   {},
                   load};
        if (support == cloth.support_motion.end() || cloth.static_friction == 0 || load == 0)
            continue;

        const auto point = transform * manifold.GetLocalContactPoint(particle);
        const auto motion = tangent(inverse.Multiply3x3(point - support->closing_to_opening * point), normal);
        if (motion.LengthSq() <= 1e-16f)
            continue;
        const auto relative = tangent(prior_motion - motion, normal);
        const auto actual = tangent(stock_delta, normal);
        // Jolt uses the static-frame friction branch for kinematic body contacts.
        const bool sticks = relative.LengthSq() <= JPH::Square(cloth.static_friction * load);
        const auto correction =
            limited(sticks ? motion - actual : -limited(relative, cloth.kinetic_friction * load), max_correction);
        const auto velocity_delta =
            sticks ? limited(motion - tangent(particle.mVelocity * cloth_tick_seconds, normal), max_correction) /
                         cloth_tick_seconds
                   : correction / cloth_tick_seconds;
        particle.mPosition += correction;
        particle.mVelocity += velocity_delta;
        contact.friction_delta = from_vec(transform.Multiply3x3(correction));
        contact.friction_velocity_delta = from_vec(transform.Multiply3x3(velocity_delta));
    }
}

} // namespace khaoz::physics
