#include "physics/world/world.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>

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
    const auto rotation = body.GetRotation();
    const auto* shape = body.GetShape();
    if (!finite(from_vec(center)) || !finite(from_vec(center - rotation * shape->GetCenterOfMass())))
        return false;
    const auto transform = JPH::RMat44::sRotationTranslation(rotation, center);
    const auto bounds = shape->GetWorldSpaceBounds(transform, JPH::Vec3::sOne());
    return bounds.IsValid() && finite(from_vec(bounds.mMin)) && finite(from_vec(bounds.mMax));
}

} // namespace

khaoz_status World::stage_rebased_bodies(khaoz_vec3 origin, JPH::Vec3Arg delta, JPH::BodyIDVector* ids,
                                         std::vector<khaoz_leaf_evidence>* leaves) const {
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
        if (!can_translate(body, delta) || !capture_leaf_bounds(leaves, placed, generation_ + 1, origin))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (ids)
            ids->push_back(entry->id);
    }
    return KHAOZ_OK;
}

khaoz_status World::preview_rebase(khaoz_vec3 new_origin, khaoz_leaf_bounds* dst, uint32_t cap,
                                   khaoz_counts& counts) const {
    std::vector<khaoz_leaf_evidence> leaves;
    const auto status = preview_rebase_rows(new_origin, leaves);
    return status == KHAOZ_OK ? copy_leaf_bounds(leaves, dst, cap, counts) : status;
}

khaoz_status World::preview_rebase_rows(khaoz_vec3 new_origin, std::vector<khaoz_leaf_evidence>& leaves) const {
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (pending_.id != 0 || !finite(new_origin))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const fp::FpScope fp;
    const auto delta = to_vec(origin_) - to_vec(new_origin);
    if (!finite(from_vec(delta)) || delta == JPH::Vec3::sZero())
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (generation_ == UINT64_MAX)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;

    leaves.reserve(logical_ids_.size());
    return stage_rebased_bodies(new_origin, delta, nullptr, &leaves);
}

khaoz_status World::rebase(khaoz_vec3 new_origin, const RebaseReadback* readback) {
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (pending_.id != 0 || !finite(new_origin))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const fp::FpScope fp;
    const auto delta = to_vec(origin_) - to_vec(new_origin);
    if (!finite(from_vec(delta)))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (readback &&
        (completed_.bodies.size() > readback->bodies.size() || completed_.contacts.size() > readback->contacts.size()))
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;

    const auto copy_completed = [&] {
        if (readback) {
            std::copy(completed_.bodies.begin(), completed_.bodies.end(), readback->bodies.begin());
            std::copy(completed_.contacts.begin(), completed_.contacts.end(), readback->contacts.begin());
        }
    };
    if (delta == JPH::Vec3::sZero()) {
        copy_completed();
        return KHAOZ_OK;
    }
    if (generation_ == UINT64_MAX)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;

    JPH::BodyIDVector ids;
    ids.reserve(logical_ids_.size());
    if (const auto status = stage_rebased_bodies(new_origin, delta, &ids, nullptr); status != KHAOZ_OK)
        return status;

    bool anchors_valid = true;
    constraints_.for_each([&](const auto& entry) {
        if (entry->anchor)
            anchors_valid &= can_translate(*entry->anchor, delta);
    });
    if (!anchors_valid)
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    auto staged = completed_;
    if (staged.bodies.size() != staged.leaf_placements.size())
        return KHAOZ_ERROR_INTERNAL;
    for (auto& row : staged.contacts)
        if (!translate(row.witness_a, delta) || !translate(row.witness_b, delta))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
    staged.leaves.clear();
    const auto previous_shift = to_vec(tick_origin_) - to_vec(origin_);
    for (size_t index = 0; index < staged.bodies.size(); ++index) {
        auto& row = staged.bodies[index];
        auto& placed = staged.leaf_placements[index];
        if (row.logical_id != placed.logical_id)
            return KHAOZ_ERROR_INTERNAL;
        if (tick_rebase_)
            placed.tick_solver_center = from_vec(to_vec(placed.tick_solver_center) + previous_shift);
        placed.center += delta;
        row.pose.position = from_vec(placed.center - placed.rotation * placed.shape_center_of_mass);
        if (!finite(row.pose.position) || !capture_leaf_bounds(&staged.leaves, placed, generation_ + 1, new_origin))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
    }

    try {
        physics_.GetBodyInterface().TranslateRigidBodies(ids.data(), int(ids.size()), delta);
        constraints_.for_each([&](const auto& entry) {
            if (entry->anchor)
                entry->anchor->TranslatePositionInternal(delta);
        });
        std::swap(completed_, staged);
        if (completed_.leaf_placements.empty()) {
            tick_origin_ = new_origin;
            tick_rebase_.reset();
        } else {
            tick_origin_ = origin_;
            tick_rebase_ = new_origin;
        }
        origin_ = new_origin;
        ++generation_;
        copy_completed();
        return KHAOZ_OK;
    } catch (...) {
        faulted_ = true;
        throw;
    }
}

} // namespace khaoz::physics
