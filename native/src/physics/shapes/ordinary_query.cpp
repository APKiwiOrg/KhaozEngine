#include "physics/world/world.hpp"

#include "physics/shapes/hull_partition_query.hpp"
#include "physics/shapes/mesh_cast_clearance.hpp"

#include "physics/world/fp_scope.hpp"

#include <Jolt/Physics/Body/Body.inl>
#include <Jolt/Physics/Collision/BroadPhase/BroadPhaseQuery.h>
#include <Jolt/Physics/Collision/CastResult.h>
#include <Jolt/Physics/Collision/CollideShape.h>
#include <Jolt/Physics/Collision/RayCast.h>
#include <Jolt/Physics/Collision/Shape/BoxShape.h>
#include <Jolt/Physics/Collision/Shape/CapsuleShape.h>
#include <Jolt/Physics/Collision/Shape/CompoundShape.h>
#include <Jolt/Physics/Collision/Shape/MeshShape.h>
#include <Jolt/Physics/Collision/Shape/SphereShape.h>
#include <Jolt/Physics/Collision/ShapeCast.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <limits>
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

enum class BoxFaceStatus : uint8_t { unclassified, clear, hit };

struct BoxFaceHit {
    BoxFaceStatus status = BoxFaceStatus::unclassified;
    float distance = 0;
    JPH::Vec3 point = JPH::Vec3::sZero();
    JPH::Vec3 normal = JPH::Vec3::sZero();
};

std::optional<JPH::Mat44> cube_rotation(JPH::QuatArg rotation) {
    if (rotation == JPH::Quat::sIdentity())
        return JPH::Mat44::sIdentity();

    constexpr uint32_t sign_bit = 0x80000000u;
    const auto stored = rotation.GetXYZW();
    std::array<float, 4> signs{};
    uint32_t magnitude = 0;
    uint32_t count = 0;
    for (uint32_t i = 0; i < signs.size(); ++i) {
        const auto bits = std::bit_cast<uint32_t>(stored[i]);
        const auto absolute = bits & ~sign_bit;
        if (absolute == 0)
            continue;
        if (count != 0 && absolute != magnitude)
            return {};
        magnitude = absolute;
        signs[i] = (bits & sign_bit) == 0 ? 1.0f : -1.0f;
        ++count;
    }
    if (count == 0 || count == 3)
        return {};

    // The common magnitude cancels. Products of the signs divided by the squared norm are dyadic.
    const auto [x, y, z, w] = signs;
    const float k = 2.0f / static_cast<float>(count);
    return JPH::Mat44({1 - k * (y * y + z * z), k * (x * y + z * w), k * (x * z - y * w), 0},
                      {k * (x * y - z * w), 1 - k * (x * x + z * z), k * (y * z + x * w), 0},
                      {k * (x * z + y * w), k * (y * z - x * w), 1 - k * (x * x + y * y), 0}, {0, 0, 0, 1});
}

bool upright_box_probe(const khaoz_query& request) {
    return request.kind != KHAOZ_QUERY_RAY &&
           (request.length == 0 || (request.pose.orientation.x == 0 && request.pose.orientation.z == 0));
}

BoxFaceHit box_face_hit(const khaoz_query& request, const JPH::Body& body, const RepresentedLeaf& leaf,
                        float half_height) {
    if (!upright_box_probe(request) || leaf.solver->GetSubType() != JPH::EShapeSubType::Box)
        return {};

    // Multiplying the stored quaternions before qualifying them can erase a real tilt.
    const auto body_rotation = cube_rotation(body.GetRotation());
    const auto leaf_rotation = cube_rotation(leaf.rotation);
    if (!body_rotation || !leaf_rotation)
        return {};
    const auto rotation = body_rotation->Multiply3x3(*leaf_rotation);
    const auto local_half = static_cast<const JPH::BoxShape&>(*leaf.solver).GetHalfExtent();
    const auto half =
        JPH::DVec3(rotation.GetAxisX().Abs() * local_half.GetX() + rotation.GetAxisY().Abs() * local_half.GetY() +
                   rotation.GetAxisZ().Abs() * local_half.GetZ());

    const auto body_center = JPH::DVec3(body.GetCenterOfMassPosition());
    const auto leaf_offset = JPH::DVec3(body_rotation->Multiply3x3(leaf.position_com));
    const auto start = (JPH::DVec3(to_vec(request.pose.position)) - body_center) - leaf_offset;
    const bool penetration = request.kind == KHAOZ_QUERY_CAPSULE_PENETRATION;
    const double range = penetration ? 0 : request.max_distance;
    const auto direction = penetration ? JPH::DVec3::sZero() : JPH::DVec3(to_vec(request.direction));
    const double radius = request.radius;
    const auto expanded = half + JPH::DVec3(0, half_height, 0);

    // An upright capsule is a sphere against a box extended by the axis half-length.
    // A supporting plane gives first contact only when the projected point is in the face interior.
    for (uint32_t axis = 0; axis < 3; ++axis) {
        const double sign = start[axis] < 0 ? -1 : 1;
        const double offset = std::abs(start[axis]) - expanded[axis];
        if (offset < 0)
            continue;
        const double gap = offset - radius;
        const double closing = -sign * direction[axis];
        if (gap > std::max(0.0, closing * range))
            return {BoxFaceStatus::clear};

        const double travel = gap > 0 ? gap / closing : 0;
        const auto position = start + direction * travel;
        const uint32_t first = (axis + 1) % 3, second = (axis + 2) % 3;
        if (std::abs(position[first]) >= expanded[first] || std::abs(position[second]) >= expanded[second])
            continue;
        if (gap == 0 && (penetration || (range > 0 && closing <= 0)))
            return {BoxFaceStatus::clear};

        auto point = JPH::DVec3::sClamp(position, -half, half);
        point.SetComponent(axis, sign * half[axis]);
        auto normal = JPH::Vec3::sZero();
        normal.SetComponent(axis, static_cast<float>(sign));
        const double distance = penetration ? -gap : travel;
        return {BoxFaceStatus::hit, static_cast<float>(distance), JPH::Vec3(body_center + (leaf_offset + point)),
                normal};
    }
    return {};
}

JPH::AABox box_candidate_bounds(const khaoz_query& request, float half_height) {
    const auto start = JPH::DVec3(to_vec(request.pose.position));
    const auto end = request.kind == KHAOZ_QUERY_CAPSULE_PENETRATION
                         ? start
                         : start + JPH::DVec3(to_vec(request.direction)) * double(request.max_distance);
    // The primitive installation cap covers displacement of the ideal box from Jolt's represented bounds.
    constexpr double placement_pad = 0.001;
    const auto half = JPH::DVec3::sReplicate(double(request.radius) + placement_pad) + JPH::DVec3(0, half_height, 0);
    auto lower = (JPH::DVec3::sMin(start, end) - half).ToVec3RoundDown();
    auto upper = (JPH::DVec3::sMax(start, end) + half).ToVec3RoundUp();
    constexpr float limit = std::numeric_limits<float>::max();
    for (uint32_t axis = 0; axis < 3; ++axis) {
        lower.SetComponent(axis, std::nextafter(lower[axis], -limit));
        upper.SetComponent(axis, std::nextafter(upper[axis], limit));
    }
    return {lower, upper};
}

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
    if (geometry.leaves.size() != 1 || feature.feature >= geometry.triangles.size() ||
        body.GetRotation() != JPH::Quat::sIdentity() || leaf.rotation != JPH::Quat::sIdentity() ||
        leaf.position_com != JPH::Vec3::sZero() || to_quat(request.pose.orientation) != JPH::Quat::sIdentity())
        return false;

    return mesh_cast_has_clearance(request, geometry.triangles[feature.feature],
                                   JPH::DVec3(body.GetCenterOfMassPosition()), reported_normal, half_height);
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
        : request_(request), half_height_(request.kind == KHAOZ_QUERY_RAY ? 0.0f : 0.5f * request.length) {
        result.generation = generation;
    }

    float half_height() const { return half_height_; }

    void add(const BodyEntry& entry, const JPH::Body& body, JPH::SubShapeID subshape, float distance,
             JPH::Vec3Arg witness, JPH::Vec3Arg normal, bool has_normal) {
        const auto feature = identity(entry, body, subshape, normal);
        if (box_face_hit(request_, body, entry.shape.geometry->leaves[feature.leaf], half_height_).status !=
            BoxFaceStatus::unclassified)
            return;
        if (feature.mesh && distance == 0 && has_normal && request_.max_distance > 0 &&
            request_.kind == KHAOZ_QUERY_CAPSULE_SWEEP &&
            separates_from_triangle(request_, entry, body, feature, normal, half_height_))
            return;
        if (!entry.shape.geometry->partitions.contains(feature.leaf))
            accept(entry, body, feature, distance, witness, normal, has_normal);
    }

    void add_box_faces(const BodyEntry& entry, const JPH::Body& body) {
        const auto& leaves = entry.shape.geometry->leaves;
        for (uint32_t id = 0; id < leaves.size(); ++id) {
            const auto& leaf = leaves[id];
            const auto hit = box_face_hit(request_, body, leaf, half_height_);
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

    khaoz_query_result result{};
    bool valid = true;

  private:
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
        }
    }

    const khaoz_query& request_;
    float half_height_;
    float best_ = 0;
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
        const auto normal =
            has_normal ? this->body_->GetWorldSpaceSurfaceNormal(hit.mSubShapeID2, point) : JPH::Vec3::sZero();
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
               uint64_t generation, khaoz_query_result& output) {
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
        if (upright_box_probe(request)) {
            BoxFaceCollector boxes(nearest, physics.GetBodyLockInterface(), lookup, selection);
            physics.GetBroadPhaseQuery().CollideAABox(box_candidate_bounds(request, nearest.half_height()), boxes);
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
        if (!run_query(physics_, requests[index], lookup, filter, partitioned_bodies_, generation_, output[index]))
            return KHAOZ_ERROR_INTERNAL;
    }
    return copy_records(std::span<const khaoz_query_result>(output), dst, cap, counts);
}

} // namespace khaoz::physics
