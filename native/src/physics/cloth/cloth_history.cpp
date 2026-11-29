#include "wearable_cloth.hpp"

#include "physics/world/fp_scope.hpp"

#include <Jolt/Physics/Body/Body.h>

namespace khaoz::physics {

khaoz_status World::reset_cloth(khaoz_token token, const khaoz_cloth_reset_desc& desc) {
    const FpScope fp;
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (pending_.id || desc.kind < KHAOZ_CLOTH_REBASE || desc.kind > KHAOZ_CLOTH_RETAIN || !finite(desc.translation) ||
        desc.support_count > cloth_max_supports || (desc.support_count && !desc.supports))
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    const std::shared_ptr<WearableCloth>* entry = nullptr;
    if (const auto status = cloth_.find(token, entry); status != KHAOZ_OK)
        return status;
    auto& cloth = **entry;
    if (desc.epoch < cloth.epoch)
        return KHAOZ_ERROR_STALE_HANDLE;
    if (cloth.staged || !desc.skin || desc.node_count != cloth.nodes.size())
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    for (uint32_t i = 0; i < desc.node_count; ++i)
        if (!finite(desc.skin[i]))
            return KHAOZ_ERROR_INVALID_ARGUMENT;

    const std::span supports(desc.supports, desc.support_count);
    if (const auto status = check_cloth_supports(supports, false); status != KHAOZ_OK)
        return status;

    auto& interface = physics_.GetBodyInterface();
    if (!supports.empty() && generation_ == UINT64_MAX)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    const auto translation = to_vec(desc.translation);
    if (desc.kind == KHAOZ_CLOTH_REBASE) {
        const auto position = interface.GetPosition(cloth.body) + translation;
        if (!finite(from_vec(position)))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        for (const auto& row : cloth.accepted)
            if (!finite(from_vec(to_vec(row.previous) + translation)) ||
                !finite(from_vec(to_vec(row.current) + translation)) ||
                !finite(from_vec(to_vec(row.contact.before_friction) + translation)))
                return KHAOZ_ERROR_INVALID_ARGUMENT;
        for (const auto& point : cloth.solver_opening)
            if (!finite(from_vec(to_vec(point) + translation)))
                return KHAOZ_ERROR_INVALID_ARGUMENT;
        interface.SetPosition(cloth.body, position, JPH::EActivation::Activate);
        for (auto& point : cloth.solver_opening)
            point = from_vec(to_vec(point) + translation);
        for (auto& row : cloth.accepted) {
            row.previous = from_vec(to_vec(row.previous) + translation);
            row.current = from_vec(to_vec(row.current) + translation);
            row.contact.before_friction = from_vec(to_vec(row.contact.before_friction) + translation);
        }
    } else if (desc.kind == KHAOZ_CLOTH_TELEPORT) {
        auto replacement = cloth.create_body(interface, std::span(desc.skin, desc.node_count));
        if (!replacement)
            return KHAOZ_ERROR_OUT_OF_MEMORY;
        const auto old_id = cloth.body;
        interface.RemoveBody(old_id);
        interface.DestroyBody(old_id);
        body_order_.removed(old_id);
        if (!interface.AssignBodyID(replacement.get())) {
            faulted_ = true;
            return KHAOZ_ERROR_INTERNAL;
        }
        auto* installed = replacement.release();
        cloth.body = installed->GetID();
        body_order_.added(cloth.body);
        cloth.motion = static_cast<JPH::SoftBodyMotionProperties*>(installed->GetMotionProperties());
        interface.AddBody(cloth.body, JPH::EActivation::Activate);
        for (uint32_t i = 0; i < desc.node_count; ++i) {
            cloth.solver_opening[i] = desc.skin[i];
            cloth.accepted[i] = {
                desc.skin[i], desc.skin[i], cloth.nodes[i].source_id, {0, {}, desc.skin[i], {}, {}, 0}, {}};
        }
    }

    for (const auto& support : supports) {
        const BodyEntry* body = nullptr;
        bodies_.find(support.body, body);
        interface.SetPositionAndRotation(body->id, to_vec(support.closing.position),
                                         to_quat(support.closing.orientation).Normalized(), JPH::EActivation::Activate);
        if (desc.kind != KHAOZ_CLOTH_REBASE)
            interface.SetLinearAndAngularVelocity(body->id, JPH::Vec3::sZero(), JPH::Vec3::sZero());
    }
    if (!supports.empty())
        ++generation_;
    cloth.epoch = desc.epoch;
    return KHAOZ_OK;
}

} // namespace khaoz::physics
