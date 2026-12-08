#include "physics/world/world.hpp"

#include "common/fp_scope.hpp"

namespace khaoz::physics {

bool capture_body_record(const JPH::Body& body, khaoz_body_record& record) {
    record = {body.GetUserData(),
              {from_vec(body.GetPosition()), from_quat(body.GetRotation())},
              from_vec(body.GetLinearVelocity()),
              from_vec(body.GetAngularVelocity()),
              body.IsActive() ? 0u : 1u};
    return valid_pose(record.pose) && finite(record.linear_velocity) && finite(record.angular_velocity);
}

khaoz_status World::read_dynamic(khaoz_token token, khaoz_body_record& record) const {
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (pending_.id != 0)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const BodyEntry* entry;
    if (const auto status = bodies_.find(token, entry); status != KHAOZ_OK)
        return status;

    const fp::FpScope fp;
    const JPH::BodyLockRead lock(physics_.GetBodyLockInterface(), entry->id);
    if (!lock.SucceededAndIsInBroadPhase())
        return KHAOZ_ERROR_INTERNAL;
    const auto& body = lock.GetBody();
    if (body.IsStatic())
        return KHAOZ_ERROR_WRONG_KIND;

    khaoz_body_record staged;
    if (!capture_body_record(body, staged))
        return KHAOZ_ERROR_INTERNAL;
    record = staged;
    return KHAOZ_OK;
}

void World::prepare_rigid_response() {
    const fp::FpScope fp;
    incoming_bounces_.clear();
    const auto& locks = physics_.GetBodyLockInterfaceNoLock();
    for (const auto& [logical_id, token] : logical_ids_) {
        const auto* entry = find_body(logical_id);
        auto& body = *locks.TryGetBody(entry->id);
        if (!body.IsActive() || !body.IsDynamic())
            continue;
        const auto linear = body.GetLinearVelocity();
        if (entry->sleep_threshold > 0) {
            const bool can_sleep = linear.LengthSq() + body.GetAngularVelocity().LengthSq() <= entry->sleep_threshold;
            if (can_sleep != body.GetAllowSleeping())
                body.SetAllowSleeping(can_sleep);
        }
        if (body.GetRestitution() > 0)
            incoming_bounces_.emplace_back(entry->id, linear);
    }
}

void World::finish_rigid_response() {
    const fp::FpScope fp;
    auto& bodies = physics_.GetBodyInterfaceNoLock();
    for (const auto& [id, incoming] : incoming_bounces_) {
        const float speed = incoming.Length();
        if (speed < 1e-4f)
            continue;
        const auto direction = incoming / speed;
        const auto outgoing = bodies.GetLinearVelocity(id);
        const float removed = speed - outgoing.Dot(direction);
        if (removed > 0.05f) {
            bodies.SetLinearVelocity(id, outgoing - direction * (bodies.GetRestitution(id) * removed));
            bodies.ActivateBody(id);
        }
    }
}

} // namespace khaoz::physics
