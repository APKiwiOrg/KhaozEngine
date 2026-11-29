#include "physics/world/world.hpp"

#include "physics/world/fp_scope.hpp"

namespace khaoz::physics {
namespace {

bool translate(khaoz_vec3& point, JPH::Vec3Arg delta) {
    point = from_vec(to_vec(point) + delta);
    return finite(point);
}

bool can_translate(const JPH::Body& body, JPH::Vec3Arg delta) {
    if (!body.IsRigidBody())
        return false;
    const auto center = body.GetCenterOfMassPosition() + delta;
    const auto transform = JPH::RMat44::sRotationTranslation(body.GetRotation(), center);
    const auto bounds = body.GetShape()->GetWorldSpaceBounds(transform, JPH::Vec3::sOne());
    return finite(from_vec(center)) && finite(from_vec(body.GetPosition() + delta)) && bounds.IsValid() &&
           finite(from_vec(bounds.mMin)) && finite(from_vec(bounds.mMax));
}

} // namespace

khaoz_status World::capture_rebased_leaves(JPH::Vec3Arg delta, std::vector<khaoz_leaf_bounds>& records,
                                           JPH::BodyIDVector* ids) const {
    for (const auto& [logical_id, token] : logical_ids_) {
        const auto* entry = find_body(logical_id);
        if (!entry)
            return KHAOZ_ERROR_INTERNAL;
        const JPH::BodyLockRead lock(physics_.GetBodyLockInterfaceNoLock(), entry->id);
        if (!lock.SucceededAndIsInBroadPhase())
            return KHAOZ_ERROR_INTERNAL;
        const auto& body = lock.GetBody();
        auto placed = entry->place(body, token);
        placed.center += delta;
        if (!can_translate(body, delta) || !capture_leaf_bounds(records, placed, generation_ + 1))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (ids)
            ids->push_back(entry->id);
    }
    return KHAOZ_OK;
}

khaoz_status World::preview_rebase(khaoz_vec3 new_origin, khaoz_leaf_bounds* dst, uint32_t cap,
                                   khaoz_counts& counts) const {
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (pending_.id != 0 || !finite(new_origin))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const FpScope fp;
    const auto delta = to_vec(origin_) - to_vec(new_origin);
    if (!finite(from_vec(delta)) || delta == JPH::Vec3::sZero())
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (generation_ == UINT64_MAX)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;

    std::vector<khaoz_leaf_bounds> leaves;
    const auto status = capture_rebased_leaves(delta, leaves, nullptr);
    if (status != KHAOZ_OK)
        return status;
    return copy_records(std::span<const khaoz_leaf_bounds>(leaves), dst, cap, counts);
}

khaoz_status World::rebase(khaoz_vec3 new_origin) {
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (pending_.id != 0 || !finite(new_origin))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const FpScope fp;
    const auto delta = to_vec(origin_) - to_vec(new_origin);
    if (!finite(from_vec(delta)))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (delta == JPH::Vec3::sZero())
        return KHAOZ_OK;
    if (generation_ == UINT64_MAX)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;

    JPH::BodyIDVector ids;
    ids.reserve(logical_ids_.size());
    std::vector<khaoz_leaf_bounds> staged_bounds;
    if (const auto status = capture_rebased_leaves(delta, staged_bounds, &ids); status != KHAOZ_OK)
        return status;

    bool anchors_valid = true;
    constraints_.for_each([&](const auto& entry) {
        if (entry->anchor)
            anchors_valid &= can_translate(*entry->anchor, delta);
    });
    if (!anchors_valid)
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    auto staged = completed_;
    for (auto& row : staged.bodies)
        if (!translate(row.pose.position, delta))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
    for (auto& row : staged.contacts)
        if (!translate(row.witness_a, delta) || !translate(row.witness_b, delta))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
    staged.leaves.clear();
    for (auto& placed : staged.leaf_placements) {
        placed.center += delta;
        if (!capture_leaf_bounds(staged.leaves, placed, generation_ + 1))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
    }

    try {
        physics_.GetBodyInterface().TranslateRigidBodies(ids.data(), int(ids.size()), delta);
        constraints_.for_each([&](const auto& entry) {
            if (entry->anchor)
                entry->anchor->TranslatePositionInternal(delta);
        });
        std::swap(completed_, staged);
        origin_ = new_origin;
        ++generation_;
        return KHAOZ_OK;
    } catch (...) {
        faulted_ = true;
        throw;
    }
}

} // namespace khaoz::physics
