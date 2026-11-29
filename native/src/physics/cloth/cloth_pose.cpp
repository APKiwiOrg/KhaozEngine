#include "wearable_cloth.hpp"

#include "physics/world/fp_scope.hpp"

#include <Jolt/Physics/Body/Body.h>

#include <cmath>

namespace khaoz::physics {

khaoz_status World::check_cloth_supports(std::span<const khaoz_cloth_support> supports, bool moving) const {
    const auto& body_interface = physics_.GetBodyInterface();
    for (size_t i = 0; i < supports.size(); ++i) {
        const auto& support = supports[i];
        for (size_t j = 0; j < i; ++j)
            if (supports[j].body == support.body)
                return KHAOZ_ERROR_INVALID_ARGUMENT;

        const BodyEntry* body = nullptr;
        if (const auto status = bodies_.find(support.body, body); status != KHAOZ_OK)
            return status;
        if (body_interface.GetMotionType(body->id) != JPH::EMotionType::Kinematic)
            return KHAOZ_ERROR_WRONG_KIND;
        if (!valid_pose(support.opening) || !valid_pose(support.closing))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto rotation = to_quat(support.closing.orientation).Normalized();
        const auto position = to_vec(support.closing.position);
        const auto center = position + rotation * body->shape.solver->GetCenterOfMass();
        const auto bounds = body->shape.solver->GetWorldSpaceBounds(JPH::Mat44::sRotationTranslation(rotation, center),
                                                                    JPH::Vec3::sOne());
        if (!finite(from_vec(bounds.mMin)) || !finite(from_vec(bounds.mMax)) ||
            !finite(from_vec((center - body_interface.GetCenterOfMassPosition(body->id)) / cloth_tick_seconds)))
            return KHAOZ_ERROR_INVALID_ARGUMENT;

        if (moving) {
            const auto start = body_interface.GetPosition(body->id);
            const auto start_rotation = body_interface.GetRotation(body->id);
            if ((start - to_vec(support.opening.position)).LengthSq() > 1e-10f ||
                std::abs(start_rotation.Dot(to_quat(support.opening.orientation))) < 0.99999f)
                return KHAOZ_ERROR_STALE_HANDLE;
        }
    }
    return KHAOZ_OK;
}

khaoz_status World::pose_cloth(khaoz_token token, const khaoz_cloth_pose_batch& pose) {
    const FpScope fp;
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (pending_.id)
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    const std::shared_ptr<WearableCloth>* entry = nullptr;
    if (const auto status = cloth_.find(token, entry); status != KHAOZ_OK)
        return status;
    auto& cloth = **entry;
    if (pose.epoch != cloth.epoch)
        return KHAOZ_ERROR_STALE_HANDLE;
    if (pose.generation == 0 && pose.node_count == 0 && pose.support_count == 0) {
        cloth.staged = 0;
        return KHAOZ_OK;
    }
    if (cloth.staged || cloth.advanced == UINT64_MAX || pose.generation != cloth.advanced + 1 ||
        pose.node_count != cloth.nodes.size() || !pose.opening || !pose.closing ||
        pose.support_count > cloth_max_supports || (pose.support_count && !pose.supports))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    for (uint32_t i = 0; i < pose.node_count; ++i)
        if (!finite(pose.opening[i]) || !finite(pose.closing[i]))
            return KHAOZ_ERROR_INVALID_ARGUMENT;

    const std::span supports(pose.supports, pose.support_count);
    if (const auto status = check_cloth_supports(supports, true); status != KHAOZ_OK)
        return status;
    for (const auto& other : wearable_cloth_) {
        if (!other->staged)
            continue;
        for (const auto& support : supports)
            for (const auto& prior : other->supports)
                if (support.body == prior.body &&
                    (!to_vec(support.closing.position).IsClose(to_vec(prior.closing.position), 1e-12f) ||
                     std::abs(to_quat(support.closing.orientation).Dot(to_quat(prior.closing.orientation))) <
                         0.999999f))
                    return KHAOZ_ERROR_INVALID_ARGUMENT;
    }

    std::copy_n(pose.opening, pose.node_count, cloth.opening.begin());
    std::copy_n(pose.closing, pose.node_count, cloth.closing.begin());
    cloth.supports.assign(supports.begin(), supports.end());
    cloth.staged = pose.generation;
    return KHAOZ_OK;
}

khaoz_status World::start_cloth_tick(float dt, uint32_t collision_steps) {
    if (wearable_cloth_.empty())
        return KHAOZ_OK;

    const FpScope fp;
    if (dt != cloth_tick_seconds || collision_steps != 1)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    for (const auto& cloth : wearable_cloth_) {
        if (!cloth->staged)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (const auto status = check_cloth_supports(cloth->supports, true); status != KHAOZ_OK)
            return status;
        JPH::BodyLockRead lock(physics_.GetBodyLockInterface(), cloth->body);
        if (!lock.SucceededAndIsInBroadPhase())
            return KHAOZ_ERROR_INTERNAL;
        const auto& body = lock.GetBody();
        const ClothCostPhaseScope material(ClothCostPhase::material);
        cloth->predict_velocity(body, physics_.GetGravity());
        cloth->metric_refused =
            cloth->metric &&
            !cloth->metric->predict(cloth->motion->GetVertices(), cloth->prior_velocity, cloth->closing,
                                    body.GetCenterOfMassTransform().InversedRotationTranslation(), dt, cloth->damping);
    }

    {
        const ClothCostPhaseScope contact(ClothCostPhase::contact);
        cloth_contacts_->begin_tick();
        for (const auto& [logical, token] : logical_ids_) {
            const auto* entry = find_body(logical);
            if (!entry)
                return KHAOZ_ERROR_INTERNAL;
            const auto* body = physics_.GetBodyLockInterfaceNoLock().TryGetBody(entry->id);
            if (!body)
                return KHAOZ_ERROR_INTERNAL;
            cloth_contacts_->capture_opening(*body, shape_token(token));
        }
    }

    for (const auto& cloth : wearable_cloth_) {
        cloth->support_motion.clear();
        for (const auto& support : cloth->supports) {
            const ClothCostPhaseScope contact(ClothCostPhase::contact);
            if (const auto status = move_kinematic(support.body, support.closing, cloth_tick_seconds);
                status != KHAOZ_OK)
                return status;
            const BodyEntry* rigid = nullptr;
            bodies_.find(support.body, rigid);
            const auto opening = JPH::Mat44::sRotationTranslation(to_quat(support.opening.orientation).Normalized(),
                                                                  to_vec(support.opening.position));
            const auto closing = JPH::Mat44::sRotationTranslation(to_quat(support.closing.orientation).Normalized(),
                                                                  to_vec(support.closing.position));
            cloth->support_motion.push_back({rigid->id, support.body, opening * closing.InversedRotationTranslation()});
        }

        if (cloth->metric_refused) {
            physics_.GetBodyInterface().RemoveBody(cloth->body);
            cloth->resume_skin = true;
            continue;
        }
        JPH::BodyLockWrite lock(physics_.GetBodyLockInterface(), cloth->body);
        if (!lock.SucceededAndIsInBroadPhase())
            return KHAOZ_ERROR_INTERNAL;
        auto& body = lock.GetBody();
        if (cloth->metric || cloth->air_decay > 0) {
            auto& vertices = cloth->motion->GetVertices();
            for (size_t i = 0; i < vertices.size(); ++i)
                if (vertices[i].mInvMass > 0)
                    vertices[i].mVelocity = cloth->prior_velocity[i];
            cloth->motion->RefreshKhaozContactBounds(dt, JPH::Vec3::sZero());
        }
        std::fill(cloth->contacts.begin(), cloth->contacts.end(), khaoz_cloth_contact{});
        // Jolt interpolates both skin buffers, including on the first valid tick after a rejected pose.
        cloth->skin(body, cloth->resume_skin ? cloth->closing : cloth->opening, scratch_);
        cloth->resume_skin = false;
        cloth->skin(body, cloth->closing, scratch_);
    }
    return KHAOZ_OK;
}

} // namespace khaoz::physics
