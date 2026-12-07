#include "physics/world/world.hpp"

#include "physics/shapes/box_face_query.hpp"
#include "physics/shapes/hull_partition_query.hpp"
#include "physics/shapes/mesh_cast_clearance.hpp"
#include "physics/shapes/ray_entry_normal.hpp"

#include "physics/world/fp_scope.hpp"

#include <Jolt/Physics/Body/Body.inl>
#include <Jolt/Physics/Collision/BroadPhase/BroadPhaseQuery.h>
#include <Jolt/Physics/Collision/CastResult.h>
#include <Jolt/Physics/Collision/CollideShape.h>
#include <Jolt/Physics/Collision/RayCast.h>
#include <Jolt/Physics/Collision/Shape/CapsuleShape.h>
#include <Jolt/Physics/Collision/Shape/CompoundShape.h>
#include <Jolt/Physics/Collision/Shape/MeshShape.h>
#include <Jolt/Physics/Collision/Shape/SphereShape.h>
#include <Jolt/Physics/Collision/ShapeCast.h>

#include <algorithm>
#include <bit>
#include <cmath>
#include <optional>
#include <tuple>
#include <vector>

namespace khaoz::physics {
namespace {

constexpr uint32_t all_mobilities =
    uint32_t{KHAOZ_MOBILITY_STATIC} | uint32_t{KHAOZ_MOBILITY_KINEMATIC} | uint32_t{KHAOZ_MOBILITY_DYNAMIC};
constexpr uint32_t base_hit_fields =
    uint32_t{KHAOZ_HIT_IDENTITY} | uint32_t{KHAOZ_HIT_DISTANCE} | uint32_t{KHAOZ_HIT_WITNESS};

std::span<const uint64_t> sorted_exclusions(const khaoz_selection& selection) {
    const std::span<const uint64_t> ids{selection.excluded_ids, selection.excluded_count};
    if (std::ranges::is_sorted(ids))
        return ids;

    // Native callers can supply IDs in any order and reuse the same input address with new contents.
    thread_local std::vector<uint64_t> scratch;
    scratch.assign(ids.begin(), ids.end());
    std::ranges::sort(scratch);
    return scratch;
}

template <class FindBody> class SelectionFilter final : public JPH::BodyFilter {
  public:
    SelectionFilter(const khaoz_selection& selection, const FindBody& find_body)
        : selection_(selection), find_body_(find_body), exclusions_(sorted_exclusions(selection)) {}

    void only_statics(bool value) { only_statics_ = value; }

    void swept_bounds(JPH::AABox bounds, JPH::Vec3Arg delta) {
        bounds.Encapsulate(JPH::AABox(bounds.mMin + delta, bounds.mMax + delta));
        bounds_ = bounds;
    }

    bool allows(const JPH::Body& body, const BodyEntry& entry) const {
        const uint32_t motion = mobility(body);
        return (!only_statics_ || motion == KHAOZ_MOBILITY_STATIC) &&
               (selection_.mobility_mask == 0 || (selection_.mobility_mask & motion) != 0) &&
               !std::ranges::binary_search(exclusions_, entry.logical_id) &&
               (selection_.layer_mask == 0 || (entry.layer_mask & selection_.layer_mask) != 0);
    }

    bool ShouldCollideLocked(const JPH::Body& body) const override {
        const auto* entry = find_body_(body.GetUserData());
        if (!entry || !allows(body, *entry) || !bounds_.Overlaps(body.GetWorldSpaceBounds()))
            return false;
        const auto& geometry = *entry->shape.geometry;
        return geometry.partitions.size() < geometry.leaves.size();
    }

  private:
    const khaoz_selection& selection_;
    const FindBody& find_body_;
    std::span<const uint64_t> exclusions_;
    bool only_statics_ = false;
    JPH::AABox bounds_;
};

struct QueryIdentity {
    uint32_t leaf;
    uint32_t feature;
    bool mesh;
    JPH::Vec3 front;
};

uint32_t box_feature(JPH::Vec3Arg local_normal) {
    const auto axis = uint32_t(local_normal.Abs().GetHighestComponentIndex());
    return 2 * axis + (local_normal[axis] < 0 ? 1u : 0u);
}

QueryIdentity identity(const BodyEntry& entry, const JPH::Body& body, JPH::SubShapeID subshape, JPH::Vec3Arg normal) {
    uint32_t leaf_id = 0;
    const auto& geometry = *entry.shape.geometry;
    if (geometry.leaves.size() > 1) {
        const auto& root = static_cast<const JPH::CompoundShape&>(*entry.shape.solver);
        JPH::SubShapeID remaining;
        leaf_id = root.GetSubShape(root.GetSubShapeIndexFromID(subshape, remaining)).mUserData;
        subshape = remaining;
    }

    const auto& leaf = geometry.leaves[leaf_id];
    const auto rotation = body.GetRotation() * leaf.rotation;
    if (leaf.solver->GetSubType() == JPH::EShapeSubType::Mesh) {
        const auto& mesh = static_cast<const JPH::MeshShape&>(*leaf.solver);
        return {leaf_id, mesh.GetTriangleUserData(subshape), true,
                rotation * mesh.GetSurfaceNormal(subshape, JPH::Vec3::sZero())};
    }

    uint32_t feature = 0;
    const auto local_normal = rotation.InverseRotate(normal);
    if (leaf.solver->GetSubType() == JPH::EShapeSubType::ConvexHull) {
        const auto face = std::lower_bound(geometry.faces.begin(), geometry.faces.end(), leaf_id,
                                           [](const auto& row, uint32_t id) { return row.leaf_id < id; });
        float best = -2;
        for (auto it = face; it != geometry.faces.end() && it->leaf_id == leaf_id; ++it) {
            const float alignment = local_normal.Dot(to_vec(it->normal));
            if (alignment > best) {
                best = alignment;
                feature = it->feature_id;
            }
        }
    } else if (leaf.solver->GetSubType() == JPH::EShapeSubType::Box) {
        feature = box_feature(local_normal);
    }
    return {leaf_id, feature, false, JPH::Vec3::sZero()};
}

bool separates_from_triangle(const khaoz_query& request, const BodyEntry& entry, const JPH::Body& body,
                             const QueryIdentity& feature, JPH::Vec3Arg reported_normal, float half_height) {
    const auto& geometry = *entry.shape.geometry;
    const auto& leaf = geometry.leaves[feature.leaf];
    if (geometry.leaves.size() != 1 || body.GetRotation() != JPH::Quat::sIdentity() ||
        leaf.rotation != JPH::Quat::sIdentity() || leaf.position_com != JPH::Vec3::sZero() ||
        to_quat(request.pose.orientation) != JPH::Quat::sIdentity())
        return false;

    const auto& triangles = geometry.triangles;
    const auto triangle = feature.feature < triangles.size() && triangles[feature.feature].feature_id == feature.feature
                              ? triangles.begin() + feature.feature
                              : std::lower_bound(
                                    triangles.begin(), triangles.end(), feature.feature,
                                    [](const auto& row, uint32_t id) { return row.feature_id < id; });
    return triangle != triangles.end() && triangle->feature_id == feature.feature &&
           mesh_cast_has_clearance(request, *triangle, JPH::DVec3(body.GetCenterOfMassPosition()), reported_normal,
                                   half_height);
}

auto result_key(const khaoz_query_result& hit) {
    const auto bits = [](khaoz_vec3 value) {
        return std::tuple(std::bit_cast<uint32_t>(value.x), std::bit_cast<uint32_t>(value.y),
                          std::bit_cast<uint32_t>(value.z));
    };
    return std::tuple(hit.logical_id, hit.leaf_id, hit.feature_id, hit.witness.x, hit.witness.y, hit.witness.z,
                      hit.normal.x, hit.normal.y, hit.normal.z, hit.fields, hit.mobility, bits(hit.witness),
                      bits(hit.normal));
}

class NearestHit {
  public:
    NearestHit(const khaoz_query& request, uint64_t generation)
        : request_(request), half_height_(request.kind == KHAOZ_QUERY_RAY ? 0.0f : 0.5f * request.length),
          box_probe_(BoxFaceProbe::make(request, half_height_)) {
        result.generation = generation;
    }

    float half_height() const { return half_height_; }
    const std::optional<BoxFaceProbe>& box_probe() const { return box_probe_; }

    void add(const BodyEntry& entry, const JPH::Body& body, JPH::SubShapeID subshape, float distance,
             JPH::Vec3Arg witness, JPH::Vec3Arg normal, bool has_normal) {
        const auto feature = identity(entry, body, subshape, normal);
        if (classifies_box_face(entry, body, feature.leaf))
            return;
        if (feature.mesh && distance == 0 && has_normal && request_.max_distance > 0 &&
            request_.kind == KHAOZ_QUERY_CAPSULE_SWEEP &&
            separates_from_triangle(request_, entry, body, feature, normal, half_height_))
            return;
        if (!entry.shape.geometry->partitions.contains(feature.leaf))
            accept(entry, body, feature, distance, witness, normal, has_normal);
    }

    void add_box_faces(const BodyEntry& entry, const JPH::Body& body) {
        if (!box_probe_)
            return;
        const auto& probe = *box_probe_;
        const auto frame = entry.shape.geometry->box_faces.frame(body);
        if (!frame)
            return;
        const auto& leaves = entry.shape.geometry->leaves;
        for (uint32_t id = 0; id < leaves.size(); ++id) {
            const auto& leaf = leaves[id];
            const auto hit = probe.classify(*frame, leaf);
            if (hit.status == BoxFaceStatus::hit) {
                const auto rotation = body.GetRotation() * leaf.rotation;
                const auto face = box_feature(rotation.InverseRotate(hit.normal));
                accept(entry, body, {id, face, false, JPH::Vec3::sZero()}, hit.distance, hit.point, hit.normal, true);
            }
        }
    }

    void add_partitions(const BodyEntry& entry, const JPH::Body& body, const PartitionedBody& installed) {
        const auto& geometry = *entry.shape.geometry;
        for (const auto& partition : geometry.partitions) {
            const uint32_t leaf = partition.first;
            if (const auto hit = query_partitioned_hull(body, installed, geometry, leaf, request_))
                accept(entry, body, {leaf, hit->feature, false, JPH::Vec3::sZero()}, hit->distance, hit->point,
                       hit->normal, hit->normal != JPH::Vec3::sZero());
        }
    }

    void refine_mesh_ray(khaoz_vec3 origin) {
        if (mesh_entry_)
            mesh_entry_->shape.geometry->mesh_ray_seams.refine(*mesh_entry_, *mesh_body_, request_, origin, result);
    }

    khaoz_query_result result{};
    bool valid = true;

  private:
    // Outside the domain every leaf of the body keeps the Jolt result here and in face discovery.
    bool classifies_box_face(const BodyEntry& entry, const JPH::Body& body, uint32_t leaf) const {
        if (!box_probe_)
            return false;
        const auto& geometry = *entry.shape.geometry;
        const auto frame = geometry.box_faces.frame(body);
        return frame && box_probe_->classify(*frame, geometry.leaves[leaf]).status != BoxFaceStatus::unclassified;
    }

    void accept(const BodyEntry& entry, const JPH::Body& body, const QueryIdentity& feature, float distance,
                JPH::Vec3Arg witness, JPH::Vec3Arg normal, bool has_normal) {
        if (!std::isfinite(distance) || !finite(from_vec(witness)) || (has_normal && !normal.IsNormalized())) {
            valid = false;
            return;
        }
        if (request_.kind != KHAOZ_QUERY_CAPSULE_PENETRATION && distance > request_.max_distance)
            return;
        if ((request_.flags & KHAOZ_QUERY_CULL_BACK_FACES) != 0 && feature.mesh &&
            feature.front.Dot(to_vec(request_.direction)) >= 0)
            return;

        const bool has_feature = has_normal || feature.mesh;
        const khaoz_query_result candidate{entry.logical_id,
                                           result.generation,
                                           base_hit_fields |
                                               (has_normal ? static_cast<uint32_t>(KHAOZ_HIT_NORMAL) : 0u) |
                                               (has_feature ? static_cast<uint32_t>(KHAOZ_HIT_FEATURE) : 0u),
                                           mobility(body),
                                           feature.leaf,
                                           has_feature ? feature.feature : 0,
                                           distance == 0 ? 0 : distance,
                                           from_vec(normal),
                                           from_vec(witness)};
        const float key = request_.kind == KHAOZ_QUERY_CAPSULE_PENETRATION ? -distance : distance;
        if (result.fields == 0 || key < best_ || (key == best_ && result_key(candidate) < result_key(result))) {
            result = candidate;
            best_ = key;
            if (request_.kind == KHAOZ_QUERY_RAY) {
                mesh_entry_ = feature.mesh ? &entry : nullptr;
                mesh_body_ = &body;
            }
        }
    }

    const khaoz_query& request_;
    float half_height_;
    std::optional<BoxFaceProbe> box_probe_;
    float best_ = 0;
    const BodyEntry* mesh_entry_ = nullptr;
    const JPH::Body* mesh_body_ = nullptr;
};

template <class Collector, class FindBody> class QueryCollector : public Collector {
  public:
    QueryCollector(NearestHit& nearest, const FindBody& find_body) : nearest_(nearest), find_body_(find_body) {}

    void OnBody(const JPH::Body& body) override { body_ = &body; }

  protected:
    void record(const JPH::SubShapeID& subshape, float distance, JPH::Vec3Arg witness, JPH::Vec3Arg normal,
                bool has_normal = true) {
        const auto* entry = find_body_(body_->GetUserData());
        if (entry)
            nearest_.add(*entry, *body_, subshape, distance, witness, normal, has_normal);
    }

    const JPH::Body* body_ = nullptr;

    NearestHit& nearest_;
    const FindBody& find_body_;
};

template <class FindBody> class RayCollector final : public QueryCollector<JPH::CastRayCollector, FindBody> {
  public:
    RayCollector(NearestHit& nearest, const FindBody& find_body, const JPH::RRayCast& ray, float range)
        : QueryCollector<JPH::CastRayCollector, FindBody>(nearest, find_body), ray_(ray), range_(range) {}

    void AddHit(const JPH::RayCastResult& hit) override {
        const auto point = ray_.GetPointOnRay(hit.mFraction);
        JPH::SubShapeID remainder;
        const bool has_normal =
            hit.mFraction > 0 || this->body_->GetShape()->GetLeafShape(hit.mSubShapeID2, remainder)->GetSubType() ==
                                     JPH::EShapeSubType::Mesh;
        const auto normal = has_normal ? ray_surface_normal(*this->body_, hit.mSubShapeID2, ray_, point, hit.mFraction)
                                       : JPH::Vec3::sZero();
        this->record(hit.mSubShapeID2, hit.mFraction * range_, point, normal, has_normal);
    }

  private:
    const JPH::RRayCast& ray_;
    float range_;
};

template <class FindBody> class SweepCollector final : public QueryCollector<JPH::CastShapeCollector, FindBody> {
  public:
    SweepCollector(NearestHit& nearest, const FindBody& find_body, JPH::Vec3Arg base, float range)
        : QueryCollector<JPH::CastShapeCollector, FindBody>(nearest, find_body), base_(base), range_(range) {}

    void AddHit(const JPH::ShapeCastResult& hit) override {
        const auto axis = hit.mPenetrationAxis;
        const auto normal = -axis.NormalizedOr(JPH::Vec3::sZero());
        this->record(hit.mSubShapeID2, hit.mFraction * range_, base_ + hit.mContactPointOn2, normal,
                     normal != JPH::Vec3::sZero());
    }

  private:
    JPH::Vec3 base_;
    float range_;
};

template <class FindBody> class OverlapCollector final : public QueryCollector<JPH::CollideShapeCollector, FindBody> {
  public:
    OverlapCollector(NearestHit& nearest, const FindBody& find_body, JPH::Vec3Arg base, bool penetration)
        : QueryCollector<JPH::CollideShapeCollector, FindBody>(nearest, find_body), base_(base),
          penetration_(penetration) {}

    void AddHit(const JPH::CollideShapeResult& hit) override {
        if (penetration_ && hit.mPenetrationDepth <= 0)
            return;
        const auto normal = -hit.mPenetrationAxis.NormalizedOr(JPH::Vec3::sZero());
        this->record(hit.mSubShapeID2, penetration_ ? hit.mPenetrationDepth : 0, base_ + hit.mContactPointOn2, normal,
                     penetration_ || normal != JPH::Vec3::sZero());
    }

  private:
    JPH::Vec3 base_;
    bool penetration_;
};

template <class FindBody> class BoxFaceCollector final : public JPH::CollideShapeBodyCollector {
  public:
    BoxFaceCollector(NearestHit& nearest, const JPH::BodyLockInterface& locks, const FindBody& lookup,
                     const SelectionFilter<FindBody>& selection)
        : nearest_(nearest), locks_(locks), lookup_(lookup), selection_(selection) {}

    void AddHit(const JPH::BodyID& id) override {
        const JPH::BodyLockRead lock(locks_, id);
        if (!lock.SucceededAndIsInBroadPhase())
            return;
        const auto& body = lock.GetBody();
        const auto* entry = lookup_(body.GetUserData());
        if (entry && selection_.allows(body, *entry))
            nearest_.add_box_faces(*entry, body);
    }

  private:
    NearestHit& nearest_;
    const JPH::BodyLockInterface& locks_;
    const FindBody& lookup_;
    const SelectionFilter<FindBody>& selection_;
};

bool valid_query(const khaoz_query& query) {
    if ((query.flags & ~uint32_t(KHAOZ_QUERY_CULL_BACK_FACES)) != 0 || !finite(query.pose.position))
        return false;
    if (query.kind != KHAOZ_QUERY_CAPSULE_PENETRATION &&
        (!std::isfinite(query.max_distance) || query.max_distance < 0 || !to_vec(query.direction).IsNormalized() ||
         !finite(from_vec(to_vec(query.pose.position) + to_vec(query.direction) * query.max_distance))))
        return false;
    if (query.kind == KHAOZ_QUERY_RAY)
        return true;
    return (query.kind == KHAOZ_QUERY_CAPSULE_SWEEP || query.kind == KHAOZ_QUERY_CAPSULE_PENETRATION) &&
           valid_pose(query.pose) && std::isfinite(query.radius) && query.radius > 0 && std::isfinite(query.length) &&
           query.length >= 0 && (query.length == 0 || query.length * 0.5f > 0) &&
           std::isfinite(query.radius + 0.5f * query.length);
}

template <class FindBody>
bool run_query(const JPH::PhysicsSystem& physics, const khaoz_query& request, const FindBody& lookup,
               SelectionFilter<FindBody>& selection, std::span<const PartitionedBody> partitioned_bodies,
               uint64_t generation, khaoz_vec3 world_origin, khaoz_query_result& output) {
    NearestHit nearest(request, generation);
    const auto origin = to_vec(request.pose.position);
    const auto direction = to_vec(request.direction);
    const bool penetration = request.kind == KHAOZ_QUERY_CAPSULE_PENETRATION;
    selection.only_statics(penetration);
    for (const auto& installed : partitioned_bodies) {
        const auto* entry = lookup(installed.logical_id);
        if (!entry)
            return false;
        const JPH::BodyLockRead lock(physics.GetBodyLockInterface(), entry->id);
        if (!lock.Succeeded())
            return false;
        const auto& body = lock.GetBody();
        if (selection.allows(body, *entry))
            nearest.add_partitions(*entry, body, installed);
    }
    const auto& solver = physics.GetNarrowPhaseQuery();
    if (request.kind == KHAOZ_QUERY_RAY) {
        const float range = request.max_distance > 0 ? request.max_distance : 1;
        const JPH::RRayCast ray(origin, direction * range);
        selection.swept_bounds(JPH::AABox(origin, origin), direction * request.max_distance);
        RayCollector collector(nearest, lookup, ray, range);
        solver.CastRay(ray, JPH::RayCastSettings(), collector, {}, {}, selection);
        nearest.refine_mesh_ray(world_origin);
    } else {
        JPH::SphereShape sphere(request.radius);
        std::optional<JPH::CapsuleShape> capsule;
        if (request.length > 0)
            capsule.emplace(nearest.half_height(), request.radius);
        const JPH::Shape* shape = capsule ? static_cast<const JPH::Shape*>(&*capsule) : &sphere;
        const auto transform =
            JPH::RMat44::sRotationTranslation(to_quat(request.pose.orientation).Normalized(), origin);
        const auto sweep = penetration ? JPH::Vec3::sZero() : direction * request.max_distance;
        selection.swept_bounds(shape->GetWorldSpaceBounds(transform, JPH::Vec3::sOne()), sweep);
        const bool cull_back_faces = (request.flags & KHAOZ_QUERY_CULL_BACK_FACES) != 0;
        if (penetration || request.max_distance == 0) {
            JPH::CollideShapeSettings settings;
            // A zero-range sweep culls by direction, while Jolt's overlap filter culls by centre position.
            if (!penetration)
                settings.mBackFaceMode = JPH::EBackFaceMode::CollideWithBackFaces;
            OverlapCollector collector(nearest, lookup, origin, penetration);
            solver.CollideShape(shape, JPH::Vec3::sOne(), transform, settings, origin, collector, {}, {}, selection);
        } else {
            JPH::ShapeCastSettings settings;
            // Outbound casts still hit convex targets they already overlap.
            settings.mBackFaceModeConvex = JPH::EBackFaceMode::CollideWithBackFaces;
            if (!cull_back_faces)
                settings.mBackFaceModeTriangles = JPH::EBackFaceMode::CollideWithBackFaces;
            settings.mReturnDeepestPoint = true;
            settings.mActiveEdgeMovementDirection = direction;
            const auto cast = JPH::RShapeCast::sFromWorldTransform(shape, JPH::Vec3::sOne(), transform,
                                                                   direction * request.max_distance);
            SweepCollector collector(nearest, lookup, origin, request.max_distance);
            solver.CastShape(cast, settings, origin, collector, {}, {}, selection);
        }
        if (const auto& probe = nearest.box_probe()) {
            BoxFaceCollector boxes(nearest, physics.GetBodyLockInterface(), lookup, selection);
            physics.GetBroadPhaseQuery().CollideAABox(probe->search_bounds(), boxes);
        }
    }
    output = nearest.result;
    return nearest.valid;
}

} // namespace

khaoz_status World::query(const khaoz_selection& selection, std::span<const khaoz_query> requests,
                          khaoz_query_result* dst, uint32_t cap, khaoz_counts& counts) const {
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (pending_.id != 0 || (selection.excluded_count != 0 && !selection.excluded_ids) ||
        (selection.mobility_mask & ~all_mobilities) != 0)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (selection.expected_generation != generation_)
        return KHAOZ_ERROR_STALE_HANDLE;
    counts.required = uint32_t(requests.size());
    if (cap < counts.required)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    if (requests.empty())
        return KHAOZ_OK;
    if (!dst)
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    const FpScope fp;
    if (!std::all_of(requests.begin(), requests.end(), valid_query))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const auto lookup = [this](uint64_t logical_id) { return find_body(logical_id); };
    SelectionFilter filter(selection, lookup);
    khaoz_query_result immediate{};
    std::vector<khaoz_query_result> bulk;
    if (requests.size() > 1)
        bulk.resize(requests.size());
    const auto output = bulk.empty() ? std::span(&immediate, 1) : std::span(bulk);
    for (size_t index = 0; index < requests.size(); ++index) {
        if (!run_query(physics_, requests[index], lookup, filter, partitioned_bodies_, generation_, origin_,
                       output[index]))
            return KHAOZ_ERROR_INTERNAL;
    }
    return copy_records(std::span<const khaoz_query_result>(output), dst, cap, counts);
}

} // namespace khaoz::physics
