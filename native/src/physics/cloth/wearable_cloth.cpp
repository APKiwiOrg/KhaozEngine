#include "wearable_cloth.hpp"

#include "physics/world/fp_scope.hpp"

#include <Jolt/Physics/Body/Body.h>
#include <Jolt/Physics/SoftBody/SoftBodyCreationSettings.h>

namespace khaoz::physics {

UnassignedBody WearableCloth::create_body(JPH::BodyInterface& interface, std::span<const khaoz_vec3> fitted) {
    // Jolt builds both local bounds from the creation vertices, while cloned constraints retain authored rest data.
    auto settings = shared->Clone();
    for (size_t i = 0; i < fitted.size(); ++i)
        settings->mVertices[i].mPosition = {fitted[i].x, fitted[i].y, fitted[i].z};
    JPH::SoftBodyCreationSettings creation(settings, JPH::RVec3::sZero(), JPH::Quat::sIdentity(), cloth_layer);
    creation.mNumIterations = iterations;
    creation.mFriction = 0;
    creation.mVertexRadius = half_thickness;
    creation.mLinearDamping = 0;
    creation.mAllowSleeping = false;
    creation.mUpdatePosition = false;
    UnassignedBody created(interface.CreateSoftBodyWithoutID(creation), {&interface});
    if (created) {
        auto& particles = *static_cast<JPH::SoftBodyMotionProperties*>(created->GetMotionProperties());
        particles.SetKhaozConstraintDamping(damping);
        if (air_decay > 0 || metric)
            particles.SetGravityFactor(0);
    }
    return created;
}

void WearableCloth::skin(JPH::Body& soft_body, std::span<const khaoz_vec3> targets, JPH::TempAllocator& scratch) {
    const auto transform = soft_body.GetCenterOfMassTransform();
    const auto inverse = transform.InversedRotationTranslation();
    auto& soft_motion = *static_cast<JPH::SoftBodyMotionProperties*>(soft_body.GetMotionProperties());
    const auto& vertices = soft_motion.GetSettings()->mVertices;
    for (size_t i = 0; i < targets.size(); ++i)
        joints[i] = JPH::Mat44::sTranslation(inverse * to_vec(targets[i]) - JPH::Vec3(vertices[i].mPosition));
    soft_motion.SkinVertices(transform, joints.data(), uint32_t(joints.size()), false, scratch);
}

bool WearableCloth::capture(JPH::Body& soft_body) {
    const auto transform = soft_body.GetCenterOfMassTransform();
    const auto& vertices =
        static_cast<const JPH::SoftBodyMotionProperties*>(soft_body.GetMotionProperties())->GetVertices();
    for (size_t i = 0; i < vertices.size(); ++i) {
        const auto position = from_vec(transform * vertices[i].mPosition);
        if (!finite(position))
            return false;
        auto contact = contacts[i];
        if (contact.normal_response == 0)
            contact.before_friction = position;
        candidate[i] = {solver_opening[i], position, nodes[i].source_id, contact,
                        from_vec(transform.Multiply3x3(vertices[i].mVelocity))};
    }
    return true;
}

bool World::capture_cloth_tick() {
    if (wearable_cloth_.empty())
        return true;

    const FpScope fp;
    auto& bodies = physics_.GetBodyInterface();
    cloth_contacts_->finish_motion(physics_.GetBodyInterfaceNoLock());
    for (const auto& cloth : wearable_cloth_) {
        if (cloth->metric_refused) {
            bodies.AddBody(cloth->body, JPH::EActivation::Activate);
            continue;
        }
        bool moved = false;
        {
            JPH::BodyLockWrite lock(physics_.GetBodyLockInterface(), cloth->body);
            if (!lock.SucceededAndIsInBroadPhase())
                return false;
            auto& body = lock.GetBody();
            moved = cloth_contacts_->apply_friction(*cloth, body);
            if (moved)
                cloth->refresh_next_bounds(body, physics_.GetGravity());
            if (!cloth->capture(body))
                return false;
        }
        if (moved)
            bodies.NotifyShapeChanged(cloth->body, JPH::Vec3::sZero(), false, JPH::EActivation::DontActivate);
    }
    return true;
}

void World::finish_cloth_tick(bool accept) noexcept {
    for (const auto& cloth : wearable_cloth_) {
        if (accept) {
            if (!cloth->metric_refused)
                for (size_t i = 0; i < cloth->candidate.size(); ++i)
                    cloth->solver_opening[i] = cloth->candidate[i].current;
            cloth->advanced = cloth->staged;
            if (!cloth->reject_readback && !cloth->metric_refused) {
                for (size_t i = 0; i < cloth->candidate.size(); ++i)
                    cloth->candidate[i].previous = cloth->accepted[i].current;
                cloth->accepted.swap(cloth->candidate);
                cloth->generation = cloth->staged;
            }
        }
        cloth->staged = 0;
        cloth->metric_refused = false;
        cloth->corrected = false;
        cloth->reject_readback = false;
    }
}

khaoz_status World::read_cloth(khaoz_token token, khaoz_cloth_vertex* dst, uint64_t generation, khaoz_counts& counts,
                               uint32_t cap) const {
    const std::shared_ptr<WearableCloth>* entry = nullptr;
    if (const auto status = cloth_.find(token, entry); status != KHAOZ_OK)
        return status;
    const auto& cloth = **entry;
    if (cloth.generation == generation)
        return copy_records(std::span<const khaoz_cloth_vertex>(cloth.accepted), dst, cap, counts);
    if (cloth.staged == generation && owns_pending_tick() && cloth.metric_refused)
        return KHAOZ_ERROR_UNSUPPORTED;
    if (cloth.staged == generation && owns_pending_tick())
        return copy_records(std::span<const khaoz_cloth_vertex>(cloth.candidate), dst, cap, counts);
    return KHAOZ_ERROR_STALE_HANDLE;
}

khaoz_status World::release_cloth(khaoz_token token) {
    if (pending_.id)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const std::shared_ptr<WearableCloth>* entry = nullptr;
    if (const auto status = cloth_.find(token, entry); status != KHAOZ_OK)
        return status;
    const FpScope fp;
    auto& interface = physics_.GetBodyInterface();
    interface.RemoveBody((*entry)->body);
    interface.DestroyBody((*entry)->body);
    body_order_.removed((*entry)->body);
    std::erase(wearable_cloth_, *entry);
    cloth_.erase(token);
    return KHAOZ_OK;
}

} // namespace khaoz::physics
