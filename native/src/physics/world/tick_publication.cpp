#include "world.hpp"

#include "abi/last_error.hpp"
#include "common/fp_scope.hpp"

#include <Jolt/Physics/Body/Body.h>

#include <algorithm>
#include <cmath>
#include <limits>
#include <span>
#include <tuple>

namespace khaoz::physics {
namespace {

uint64_t calling_thread() noexcept {
    static std::atomic<uint64_t> next{1};
    thread_local const auto identity = next.fetch_add(1, std::memory_order_relaxed);
    return identity;
}

auto contact_key(const khaoz_contact_record& row) noexcept {
    return std::tie(row.body_a, row.body_b, row.feature_a, row.feature_b, row.witness_a.x, row.witness_a.y,
                    row.witness_a.z, row.witness_b.x, row.witness_b.y, row.witness_b.z, row.normal.x, row.normal.y,
                    row.normal.z, row.penetration, row.point_count);
}

khaoz_vec3 normalized(JPH::Vec3Arg v) noexcept {
    const auto value = from_vec(v);
    return {value.x == 0 ? 0 : value.x, value.y == 0 ? 0 : value.y, value.z == 0 ? 0 : value.z};
}

} // namespace

void ContactCollector::begin(size_t limit) {
    if (limit > capacity_) {
        storage_ = std::make_unique_for_overwrite<khaoz_contact_record[]>(limit);
        capacity_ = limit;
    }
    limit_ = limit;
    next_.store(0, std::memory_order_relaxed);
}

bool ContactCollector::copy_to(std::vector<khaoz_contact_record>& records) const {
    const auto written = next_.load(std::memory_order_relaxed);
    if (written > limit_)
        return false;
    records.assign(storage_.get(), storage_.get() + size_t(written));
    return true;
}

void ContactCollector::OnContactAdded(const JPH::Body& a, const JPH::Body& b, const JPH::ContactManifold& manifold,
                                      JPH::ContactSettings&) {
    record(a, b, manifold);
}

void ContactCollector::OnContactPersisted(const JPH::Body& a, const JPH::Body& b, const JPH::ContactManifold& manifold,
                                          JPH::ContactSettings&) {
    record(a, b, manifold);
}

void ContactCollector::record(const JPH::Body& a, const JPH::Body& b, const JPH::ContactManifold& manifold) noexcept {
    if (a.GetUserData() == 0 || b.GetUserData() == 0)
        return;
    const auto count = manifold.mRelativeContactPointsOn1.size();
    const auto start = next_.fetch_add(count, std::memory_order_relaxed);
    if (start + count > limit_)
        return;
    const bool swap = a.GetUserData() > b.GetUserData();
    const auto normal = normalized(swap ? -manifold.mWorldSpaceNormal : manifold.mWorldSpaceNormal);
    for (uint32_t point = 0; point < count; ++point) {
        const auto pa = normalized(manifold.GetWorldSpaceContactPointOn1(point));
        const auto pb = normalized(manifold.GetWorldSpaceContactPointOn2(point));
        storage_[size_t(start + point)] = {swap ? b.GetUserData() : a.GetUserData(),
                                           swap ? a.GetUserData() : b.GetUserData(),
                                           0,
                                           0,
                                           normal,
                                           swap ? pb : pa,
                                           swap ? pa : pb,
                                           manifold.mPenetrationDepth == 0 ? 0 : manifold.mPenetrationDepth,
                                           count,
                                           0};
    }
}

bool World::capture_bodies() {
    physics_.GetBodies(body_ids_);
    for (const auto id : body_ids_) {
        const JPH::BodyLockRead lock(physics_.GetBodyLockInterfaceNoLock(), id);
        if (!lock.Succeeded())
            return false;
        const auto& body = lock.GetBody();
        if (body.GetUserData() == 0)
            continue;
        khaoz_body_record record;
        if (!capture_body_record(body, record))
            return false;
        pending_.bodies.push_back(record);
    }
    std::sort(pending_.bodies.begin(), pending_.bodies.end(),
              [](const auto& a, const auto& b) { return a.logical_id < b.logical_id; });
    return true;
}

bool World::capture_leaves(std::vector<khaoz_leaf_evidence>& records, uint64_t generation,
                           std::vector<PlacedGeometry>* placements) const {
    records.clear();
    if (placements) {
        placements->clear();
        placements->reserve(logical_ids_.size());
    }
    records.reserve(logical_ids_.size());
    for (const auto& [logical_id, token] : logical_ids_) {
        const auto* entry = find_body(logical_id);
        if (!entry)
            return false;
        const JPH::BodyLockRead lock(physics_.GetBodyLockInterface(), entry->id);
        if (!lock.SucceededAndIsInBroadPhase())
            return false;
        auto placed = entry->place(lock.GetBody(), token);
        if (!capture_leaf_bounds(&records, placed, generation, origin_))
            return false;
        if (placements)
            placements->push_back(std::move(placed));
    }
    if (placements)
        std::sort(placements->begin(), placements->end(),
                  [](const auto& a, const auto& b) { return a.logical_id < b.logical_id; });
    std::sort(records.begin(), records.end(), [](const auto& a, const auto& b) {
        return std::tie(a.bounds.logical_id, a.bounds.leaf_id) < std::tie(b.bounds.logical_id, b.bounds.leaf_id);
    });
    return true;
}

khaoz_status World::prepare(float dt, uint32_t collision_steps, uint64_t& pending) {
    pending = 0;
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    const fp::FpScope fp;
    if (pending_.id != 0 || !std::isfinite(dt) || dt <= 0 || collision_steps == 0 ||
        collision_steps > uint32_t(std::numeric_limits<int>::max()) || completed_.id == UINT64_MAX)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (generation_ == UINT64_MAX)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    if (dt / float(collision_steps) <= 0)
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    // A discrete manifold has at most four points. Linear casts can add a second callback per substep.
    const uint64_t contact_rows = uint64_t(contact_capacity_) * collision_steps * 8;
    if (contact_rows > UINT32_MAX)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;

    body_ids_.reserve(physics_.GetNumBodies());
    pending_.bodies.clear();
    pending_.bodies.reserve(physics_.GetNumBodies());
    contacts_.begin(size_t(contact_rows));
    // Jolt reserves at least four constraints even when the requested contact capacity is smaller.
    contacts_.begin_solve_order(size_t(std::max(contact_capacity_, 4u)) * collision_steps);
    try {
        update_drives(dt);
        prepare_rigid_response();
        if (const auto status = update(dt, collision_steps); status != KHAOZ_OK) {
            faulted_ = true;
            return status;
        }
        finish_rigid_response();
        if (!contacts_.copy_to(pending_.contacts) || !capture_solve_order()) {
            faulted_ = true;
            abi::set_last_error("The step exceeded its contact evidence budget.");
            return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        }
        if (!capture_bodies() || !capture_leaves(pending_.leaves, generation_ + 1, &pending_.leaf_placements) ||
            !std::all_of(pending_.contacts.begin(), pending_.contacts.end(), [](const auto& row) {
                return finite(row.normal) && finite(row.witness_a) && finite(row.witness_b) &&
                       std::isfinite(row.penetration);
            })) {
            faulted_ = true;
            abi::set_last_error("The step returned non-finite physics evidence.");
            return KHAOZ_ERROR_INTERNAL;
        }
        completed_.bodies.reserve(pending_.bodies.size());
        completed_.contacts.reserve(pending_.contacts.size());
        completed_.leaves.reserve(pending_.leaves.size());
        completed_.leaf_placements.reserve(pending_.leaf_placements.size());
        std::sort(pending_.contacts.begin(), pending_.contacts.end(),
                  [](const auto& a, const auto& b) { return contact_key(a) < contact_key(b); });
    } catch (...) {
        faulted_ = true;
        throw;
    }

    pending = pending_.id = completed_.id + 1;
    writer_ = calling_thread();
    return KHAOZ_OK;
}

khaoz_status World::publish(uint64_t pending, bool accept, uint64_t& completed) {
    completed = completed_.id;
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (pending == 0 || pending_.id != pending || writer_ != calling_thread())
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    writer_ = 0;
    if (accept) {
        std::swap(completed_, pending_);
        tick_origin_ = origin_;
        tick_rebase_.reset();
        completed = completed_.id;
        ++generation_;
    } else {
        faulted_ = true;
    }
    pending_.leaf_placements.clear();
    pending_.id = 0;
    return faulted_ ? KHAOZ_ERROR_FAULTED : KHAOZ_OK;
}

khaoz_status World::read(uint64_t tick, RecordKind record_kind, void* dst, uint32_t cap, khaoz_counts& counts) const {
    counts = {};
    if (record_kind == RecordKind::rebase_leaf_evidence) {
        if (!dst)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (tick != generation_)
            return KHAOZ_ERROR_STALE_HANDLE;
        khaoz_rebase_evidence request;
        std::memcpy(&request, dst, sizeof(request));
        std::vector<khaoz_leaf_evidence> leaves;
        const auto status = preview_rebase_rows(request.origin, leaves);
        return status == KHAOZ_OK
                   ? copy_records(std::span<const khaoz_leaf_evidence>(leaves), request.rows, cap, counts)
                   : status;
    }
    if (record_kind == RecordKind::live_leaf_bounds || record_kind == RecordKind::live_leaf_evidence ||
        record_kind == RecordKind::live_origin) {
        if (faulted_)
            return KHAOZ_ERROR_FAULTED;
        if (pending_.id != 0)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        if (tick != generation_)
            return KHAOZ_ERROR_STALE_HANDLE;
        if (record_kind == RecordKind::live_origin)
            return copy_records(std::span(&origin_, 1), dst, cap, counts);
        const fp::FpScope fp;
        std::vector<khaoz_leaf_evidence> leaves;
        if (!capture_leaves(leaves, generation_))
            return KHAOZ_ERROR_INTERNAL;
        return record_kind == RecordKind::live_leaf_bounds
                   ? copy_leaf_bounds(leaves, dst, cap, counts)
                   : copy_records(std::span<const khaoz_leaf_evidence>(leaves), dst, cap, counts);
    }
    const Tick* result;
    if (tick == completed_.id)
        result = &completed_;
    else if (tick == pending_.id && writer_ == calling_thread())
        result = &pending_;
    else
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    switch (record_kind) {
    case RecordKind::body:
        return copy_records(std::span(result->bodies), dst, cap, counts);
    case RecordKind::contact:
        return copy_records(std::span(result->contacts), dst, cap, counts);
    case RecordKind::leaf_bounds:
        return copy_leaf_bounds(result->leaves, dst, cap, counts);
    case RecordKind::leaf_evidence:
        return copy_records(std::span(result->leaves), dst, cap, counts);
    default:
        return KHAOZ_ERROR_UNSUPPORTED;
    }
}

} // namespace khaoz::physics
