#include "wearable_cloth.hpp"

#include "physics/world/fp_scope.hpp"

#include <Jolt/Physics/Body/Body.h>

namespace khaoz::physics {

void WearableCloth::skin(JPH::Body& body, std::span<const khaoz_vec3> targets, bool reset,
                         JPH::TempAllocator& scratch) {
    const auto transform = body.GetCenterOfMassTransform();
    const auto inverse = transform.InversedRotationTranslation();
    for (size_t i = 0; i < targets.size(); ++i)
        joints[i] = JPH::Mat44::sTranslation(inverse * to_vec(targets[i]) - to_vec(nodes[i].rest));
    auto& motion = *static_cast<JPH::SoftBodyMotionProperties*>(body.GetMotionProperties());
    motion.SkinVertices(transform, joints.data(), uint32_t(joints.size()), reset, scratch);
    if (reset)
        for (auto& vertex : motion.GetVertices())
            vertex.mPreviousPosition = vertex.mPosition;
}

bool WearableCloth::capture(JPH::Body& body) {
    const auto transform = body.GetCenterOfMassTransform();
    const auto& vertices = static_cast<const JPH::SoftBodyMotionProperties*>(body.GetMotionProperties())->GetVertices();
    for (size_t i = 0; i < vertices.size(); ++i) {
        const auto position = from_vec(transform * vertices[i].mPosition);
        if (!finite(position))
            return false;
        candidate[i] = {accepted[i].current, position, nodes[i].source_id};
    }
    return true;
}

bool World::capture_cloth_tick() {
    if (wearable_cloth_.empty())
        return true;

    const FpScope fp;
    for (const auto& cloth : wearable_cloth_) {
        JPH::BodyLockWrite lock(physics_.GetBodyLockInterface(), cloth->body);
        if (!lock.SucceededAndIsInBroadPhase() || !cloth->capture(lock.GetBody()))
            return false;
    }
    return true;
}

void World::finish_cloth_tick(bool accept) noexcept {
    for (const auto& cloth : wearable_cloth_) {
        if (accept) {
            cloth->accepted.swap(cloth->candidate);
            cloth->generation = cloth->staged;
        }
        cloth->staged = 0;
    }
}

khaoz_status World::read_cloth(khaoz_token token, uint64_t generation, khaoz_cloth_vertex* dst, uint32_t cap,
                               khaoz_counts& counts) const {
    const std::shared_ptr<WearableCloth>* entry = nullptr;
    if (const auto status = cloth_.find(token, entry); status != KHAOZ_OK)
        return status;
    const auto& cloth = **entry;
    if (cloth.generation != generation)
        return KHAOZ_ERROR_STALE_HANDLE;
    return copy_records(std::span<const khaoz_cloth_vertex>(cloth.accepted), dst, cap, counts);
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
    std::erase(wearable_cloth_, *entry);
    cloth_.erase(token);
    return KHAOZ_OK;
}

} // namespace khaoz::physics
