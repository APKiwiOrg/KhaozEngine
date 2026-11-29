#include "wearable_cloth.hpp"

#include "physics/world/fp_scope.hpp"

#include <Jolt/Physics/Body/Body.h>

#include <cmath>

namespace khaoz::physics {
namespace {

constexpr float correction_cap = .004f;
constexpr float rounding = .000001f;

} // namespace

bool WearableCloth::within_skin(size_t index, JPH::Vec3Arg local) const {
    const auto& node = nodes[index];
    if (node.max_distance == 0)
        return (local - motion->GetVertices()[index].mPosition).LengthSq() <= JPH::Square(rounding);
    const auto skin_index = static_cast<int>(index);
    const auto skin = motion->GetSkinnedVertexPositions()[skin_index];
    if ((local - skin).LengthSq() > JPH::Square(node.max_distance + rounding))
        return false;
    if (node.backstop_radius <= 0 || node.backstop_distance >= node.max_distance)
        return true;
    const auto normal = motion->GetSkinnedVertexNormals()[skin_index];
    const auto center = skin - (node.backstop_distance + node.backstop_radius) * normal;
    return (local - center).Length() + rounding >= node.backstop_radius;
}

JPH::Vec3 WearableCloth::bound_to_skin(size_t index, JPH::Vec3Arg local) const {
    const auto& node = nodes[index];
    if (node.max_distance == 0)
        return motion->GetVertices()[index].mPosition;
    const auto skin_index = static_cast<int>(index);
    const auto skin = motion->GetSkinnedVertexPositions()[skin_index];
    auto bounded = local;
    if (node.backstop_radius > 0 && node.backstop_distance < node.max_distance) {
        const auto normal = motion->GetSkinnedVertexNormals()[skin_index];
        const auto center = skin - (node.backstop_distance + node.backstop_radius) * normal;
        const auto delta = bounded - center;
        const float length = delta.Length();
        if (length < node.backstop_radius)
            bounded = center + node.backstop_radius * (length > 0 ? delta / length : normal);
    }
    const auto delta = bounded - skin;
    const float square = delta.LengthSq();
    if (square > JPH::Square(node.max_distance))
        bounded = skin + std::sqrt(JPH::Square(node.max_distance) / square) * delta;
    return bounded;
}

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

    if (cloth.corrected || cloth.reject_readback || cloth.metric_refused)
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
            if (vertices[i].mInvMass == 0.0f &&
                (to_vec(positions[i]) != to_vec(cloth.candidate[i].current) ||
                 (!response.empty() &&
                  (response[i].load != 0 || to_vec(response[i].velocity_delta) != JPH::Vec3::sZero()))))
                return KHAOZ_ERROR_INVALID_ARGUMENT;
            if (!response.empty() &&
                (!finite(response[i].normal) || !finite(response[i].velocity_delta) ||
                 !finite(response[i].friction_velocity_delta) || !std::isfinite(response[i].load) ||
                 response[i].load < 0 || response[i].load > correction_cap + rounding ||
                 to_vec(response[i].friction_velocity_delta).LengthSq() >
                     JPH::Square((.001f + rounding) / cloth_tick_seconds) ||
                 to_vec(response[i].velocity_delta).LengthSq() >
                     JPH::Square((response[i].load + .001f + rounding) / cloth_tick_seconds)))
                return KHAOZ_ERROR_INVALID_ARGUMENT;
            if (vertices[i].mInvMass == 0.0f)
                continue;
            const auto proposed = inverse * to_vec(positions[i]);
            const auto delta = proposed - vertices[i].mPosition;
            if (delta.LengthSq() > JPH::Square(correction_cap + rounding) || !cloth.within_skin(i, proposed))
                return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        for (size_t i = 0; i < positions.size(); ++i) {
            auto& vertex = vertices[i];
            if (vertex.mInvMass == 0.0f)
                continue;
            const auto proposed = inverse * to_vec(positions[i]);
            const auto delta = proposed - vertex.mPosition;
            const auto data = response.empty() ? khaoz_cloth_face_response{} : response[i];
            vertex.mVelocity += inverse.Multiply3x3(to_vec(data.velocity_delta));
            cloth.candidate[i].velocity = from_vec(body.GetCenterOfMassTransform().Multiply3x3(vertex.mVelocity));
            if (!response.empty()) {
                auto& contact = cloth.candidate[i].contact;
                if (data.load > 0)
                    contact.normal = data.normal;
                contact.normal_response += data.load;
                contact.friction_velocity_delta =
                    from_vec(to_vec(contact.friction_velocity_delta) + to_vec(data.friction_velocity_delta));
            }
            vertex.mPreviousPosition += delta;
            vertex.mPosition = proposed;
            cloth.candidate[i].current = positions[i];
        }
        cloth.refresh_next_bounds(body, physics_.GetGravity());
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
    body_order_.removed(entry->id);
    logical_ids_.erase(entry->logical_id);
    bodies_.erase(token);
    ++generation_;
    return KHAOZ_OK;
}

} // namespace khaoz::physics
