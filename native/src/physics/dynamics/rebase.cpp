#include "physics/world/world.hpp"

#include "physics/world/fp_scope.hpp"

#include <cmath>
#include <limits>

namespace khaoz::physics {
namespace {

bool translate(khaoz_vec3& point, JPH::Vec3Arg delta) {
    point = from_vec(to_vec(point) + delta);
    return finite(point);
}

bool translate_bound(khaoz_vec3& bound, JPH::Vec3Arg delta, float direction) {
    if (!translate(bound, delta))
        return false;
    bound = {std::nextafter(bound.x, direction), std::nextafter(bound.y, direction),
             std::nextafter(bound.z, direction)};
    return finite(bound);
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
    for (const auto& [logical_id, token] : logical_ids_) {
        const auto* entry = find_body(logical_id);
        const JPH::BodyLockRead lock(physics_.GetBodyLockInterfaceNoLock(), entry->id);
        if (!lock.SucceededAndIsInBroadPhase())
            return KHAOZ_ERROR_INTERNAL;
        const auto& body = lock.GetBody();
        if (!can_translate(body, delta) || !capture_leaf_bounds(staged_bounds, body, token, generation_ + 1,
                                                                entry->layer_mask, *entry->shape.geometry, delta))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        ids.push_back(entry->id);
    }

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
    for (auto& row : staged.leaves) {
        const auto infinity = std::numeric_limits<float>::infinity();
        if (!translate(row.pose.position, delta) || !translate_bound(row.minimum, delta, -infinity) ||
            !translate_bound(row.maximum, delta, infinity))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        row.generation = generation_ + 1;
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
