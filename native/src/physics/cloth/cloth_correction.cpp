#include "wearable_cloth.hpp"

#include "physics/world/fp_scope.hpp"

#include <Jolt/Physics/Body/Body.h>

namespace khaoz::physics {
namespace {

constexpr float correction_cap = .004f;
constexpr float rounding = .000001f;

bool within_skin(const WearableCloth& cloth, size_t index, JPH::Vec3Arg corrected) {
    const auto& node = cloth.nodes[index];
    if (node.max_distance == 0)
        return (corrected - cloth.motion->GetVertices()[index].mPosition).LengthSq() <= JPH::Square(rounding);
    const auto skin_index = static_cast<int>(index);
    const auto skin = cloth.motion->GetSkinnedVertexPositions()[skin_index];
    if ((corrected - skin).LengthSq() > JPH::Square(node.max_distance + rounding))
        return false;
    if (node.backstop_radius <= 0 || node.backstop_distance >= node.max_distance)
        return true;
    const auto normal = cloth.motion->GetSkinnedVertexNormals()[skin_index];
    const auto center = skin - (node.backstop_distance + node.backstop_radius) * normal;
    return (corrected - center).Length() + rounding >= node.backstop_radius;
}

} // namespace

khaoz_status World::correct_cloth(khaoz_token token, std::span<const khaoz_vec3> positions, uint64_t generation,
                                  std::span<const khaoz_cloth_face_response> response) {
    if (!owns_pending_tick())
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const std::shared_ptr<WearableCloth>* entry = nullptr;
    if (const auto status = cloth_.find(token, entry); status != KHAOZ_OK)
        return status;
    auto& cloth = **entry;
    if (cloth.staged != generation || positions.size() != cloth.nodes.size())
        return KHAOZ_ERROR_STALE_HANDLE;

    if (cloth.corrected || cloth.reject_readback)
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    const FpScope fp;
    {
        const JPH::BodyLockWrite lock(physics_.GetBodyLockInterface(), cloth.body);
        if (!lock.SucceededAndIsInBroadPhase())
            return KHAOZ_ERROR_INTERNAL;
        auto& body = lock.GetBody();
        const auto inverse = body.GetCenterOfMassTransform().InversedRotationTranslation();
        auto& vertices = cloth.motion->GetVertices();
        for (size_t i = 0; i < positions.size(); ++i) {
            if (!finite(positions[i]))
                return KHAOZ_ERROR_INVALID_ARGUMENT;
            if (vertices[i].mInvMass == 0.0f && (to_vec(positions[i]) != to_vec(cloth.candidate[i].current) ||
                                                 (!response.empty() && response[i].load != 0)))
                return KHAOZ_ERROR_INVALID_ARGUMENT;
            if (!response.empty() && (!finite(response[i].normal) || !finite(response[i].support_motion) ||
                                      !std::isfinite(response[i].load) || response[i].load < 0 ||
                                      response[i].load > correction_cap + rounding))
                return KHAOZ_ERROR_INVALID_ARGUMENT;
            const auto proposed = inverse * to_vec(positions[i]);
            const auto delta = proposed - vertices[i].mPosition;
            if (delta.LengthSq() > JPH::Square(correction_cap + rounding) || !within_skin(cloth, i, proposed))
                return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        for (size_t i = 0; i < positions.size(); ++i) {
            auto& vertex = vertices[i];
            const auto proposed = inverse * to_vec(positions[i]);
            const auto delta = proposed - vertex.mPosition;
            const auto data = response.empty() ? khaoz_cloth_face_response{} : response[i];
            const auto support_motion = inverse.Multiply3x3(to_vec(data.support_motion));
            const auto normal = data.load == 0
                                    ? delta.NormalizedOr(JPH::Vec3::sZero())
                                    : inverse.Multiply3x3(to_vec(data.normal)).NormalizedOr(JPH::Vec3::sZero());
            const auto relative = vertex.mVelocity * cloth_tick_seconds - support_motion;
            const auto rotation = body.GetCenterOfMassTransform();
            const auto inward = std::max(0.0f, -relative.Dot(normal));
            vertex.mVelocity += (std::min(inward, std::max(data.load, delta.Length())) / cloth_tick_seconds) * normal;
            if (data.load > 0 && cloth.contacts[i].normal_response == 0 && cloth.static_friction > 0) {
                const auto tangential = relative - relative.Dot(normal) * normal;
                const float length = tangential.Length();
                const float amount = length <= cloth.static_friction * data.load
                                         ? length
                                         : std::min(length, cloth.kinetic_friction * data.load);
                const auto change =
                    -std::min(.001f, amount) * tangential.NormalizedOr(JPH::Vec3::sZero()) / cloth_tick_seconds;
                vertex.mVelocity += change;
                cloth.candidate[i].contact.normal = from_vec(rotation.Multiply3x3(normal));
                cloth.candidate[i].contact.normal_response = data.load;
                cloth.candidate[i].contact.friction_velocity_delta = from_vec(rotation.Multiply3x3(change));
            }
            vertex.mPreviousPosition += delta;
            vertex.mPosition = proposed;
            cloth.candidate[i].current = positions[i];
        }
        const auto gravity = inverse.Multiply3x3(cloth.motion->GetGravityFactor() * physics_.GetGravity());
        const auto displacement =
            (0.5f * (1 + 1.0f / float(cloth.iterations)) * JPH::Square(cloth_tick_seconds)) * gravity;
        cloth.motion->RefreshKhaozContactBounds(cloth_tick_seconds, displacement);
    }
    cloth.corrected = true;
    physics_.GetBodyInterface().NotifyShapeChanged(cloth.body, JPH::Vec3::sZero(), false,
                                                   JPH::EActivation::DontActivate);
    return KHAOZ_OK;
}

// Both identifiers must match the pending cloth publication. NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
khaoz_status World::reject_cloth_tick(khaoz_token token, uint64_t generation) {
    if (!owns_pending_tick())
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const std::shared_ptr<WearableCloth>* entry = nullptr;
    if (const auto status = cloth_.find(token, entry); status != KHAOZ_OK)
        return status;
    if ((*entry)->staged != generation)
        return KHAOZ_ERROR_STALE_HANDLE;
    (*entry)->reject_readback = true;
    return KHAOZ_OK;
}

khaoz_status World::remove_cloth_support(khaoz_token token) {
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (pending_.id || generation_ == UINT64_MAX)
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    const BodyEntry* entry = nullptr;
    if (const auto status = bodies_.find(token, entry); status != KHAOZ_OK)
        return status;
    if (!entry->cosmetic)
        return KHAOZ_ERROR_WRONG_KIND;
    for (const auto& cloth : wearable_cloth_)
        if (cloth->staged)
            return KHAOZ_ERROR_INVALID_ARGUMENT;

    const FpScope fp;
    auto& bodies = physics_.GetBodyInterface();
    bodies.RemoveBody(entry->id);
    bodies.DestroyBody(entry->id);
    logical_ids_.erase(entry->logical_id);
    bodies_.erase(token);
    ++generation_;
    return KHAOZ_OK;
}

} // namespace khaoz::physics
