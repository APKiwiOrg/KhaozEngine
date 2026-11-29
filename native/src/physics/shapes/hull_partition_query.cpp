#include "physics/shapes/hull_partition_query.hpp"

#include "physics/shapes/hull_feature_touch.hpp"
#include "physics/world/world.hpp"

#include <Jolt/Geometry/EPAPenetrationDepth.h>
#include <Jolt/Physics/Body/Body.inl>
#include <Jolt/Physics/Collision/Shape/CapsuleShape.h>
#include <Jolt/Physics/Collision/Shape/SphereShape.h>
#include <Jolt/Physics/Collision/ShapeCast.h>

#include <algorithm>
#include <cmath>

namespace khaoz::physics {
namespace {

struct HullBoundary {
    const RepresentedGeometry& geometry;
    const PartitionedHull& hull;
    JPH::Vec3 center;
    JPH::Vec3 authored_origin;
    JPH::Quat rotation;

    std::span<const khaoz_geometry_face> faces() const {
        return std::span(geometry.faces).subspan(hull.first_face, hull.face_count);
    }
};

class HullSupport {
  public:
    explicit HullSupport(std::span<const JPH::Vec3> points) : points_(points) {}

    JPH::Vec3 GetSupport(JPH::Vec3Arg direction) const {
        const auto point = std::max_element(points_.begin(), points_.end(), [direction](auto a, auto b) {
            return a.Dot(direction) < b.Dot(direction);
        });
        return *point;
    }

  private:
    std::span<const JPH::Vec3> points_;
};

double dot(JPH::Vec3Arg a, JPH::Vec3Arg b) {
    return double(a.GetX()) * b.GetX() + double(a.GetY()) * b.GetY() + double(a.GetZ()) * b.GetZ();
}

double signed_offset(JPH::Vec3Arg normal, JPH::Vec3Arg point, JPH::Vec3Arg anchor) {
    return normal.GetX() * (double(point.GetX()) - anchor.GetX()) +
           normal.GetY() * (double(point.GetY()) - anchor.GetY()) +
           normal.GetZ() * (double(point.GetZ()) - anchor.GetZ());
}

std::optional<PartitionHit> raycast(const HullBoundary& boundary, const khaoz_query& request) {
    const auto origin = to_vec(request.pose.position);
    const auto direction = to_vec(request.direction);
    const auto from = boundary.rotation.InverseRotate(origin - boundary.center);
    const auto ray = boundary.rotation.InverseRotate(direction);
    double enter = 0;
    double leave = request.max_distance;
    const khaoz_geometry_face* entry_face = nullptr;
    for (const auto& face : boundary.faces()) {
        const auto normal = to_vec(face.normal);
        const auto point = to_vec(boundary.geometry.vertices[face.first_vertex].position);
        const double gap = dot(normal, point - from);
        const double rate = dot(normal, ray);
        if (rate == 0) {
            if (gap < 0)
                return std::nullopt;
            continue;
        }
        const double distance = gap / rate;
        if (rate > 0)
            leave = std::min(leave, distance);
        else if (distance > enter) {
            enter = distance;
            entry_face = &face;
        }
        if (enter > leave)
            return std::nullopt;
    }
    if (!entry_face)
        return PartitionHit{origin, JPH::Vec3::sZero(), 0, 0};
    const auto distance = float(enter);
    const auto normal = boundary.rotation * to_vec(entry_face->normal);
    return PartitionHit{origin + direction * distance, normal.Normalized(), distance, entry_face->feature_id};
}

uint32_t nearest_feature(const HullBoundary& boundary, JPH::Vec3Arg normal) {
    const auto faces = boundary.faces();
    const auto face = std::max_element(faces.begin(), faces.end(), [normal](const auto& a, const auto& b) {
        return to_vec(a.normal).Dot(normal) < to_vec(b.normal).Dot(normal);
    });
    return face->feature_id;
}

struct InitialCapsuleContact {
    bool separates = false;
    bool excludes_penetration = false;
    std::optional<PartitionHit> touch;
};

std::optional<JPH::Vec3> tangent_witness(const HullBoundary& boundary, const CapsuleAxis& capsule,
                                         const khaoz_geometry_face& support_face) {
    const auto normal = to_vec(support_face.normal);
    const auto radial_point = capsule.center - normal.Normalized() * capsule.radius;
    const double axial = dot(normal, capsule.direction);
    double lower = axial < 0 ? capsule.half_length : -capsule.half_length;
    double upper = axial > 0 ? -capsule.half_length : capsule.half_length;
    for (const auto& face : boundary.faces()) {
        if (face.feature_id == support_face.feature_id)
            continue;
        const auto other = to_vec(face.normal);
        const double offset = signed_offset(other, radial_point, boundary.hull.face_anchors[face.feature_id]);
        const double rate = dot(other, capsule.direction);
        if (rate > 0)
            upper = std::min(upper, -offset / rate);
        else if (rate < 0)
            lower = std::max(lower, -offset / rate);
        else if (offset > 0)
            return std::nullopt;
        if (lower > upper)
            return std::nullopt;
    }
    return radial_point + capsule.direction * float(std::clamp(0.0, lower, upper));
}

InitialCapsuleContact initial_contact(const HullBoundary& boundary, const CapsuleAxis& capsule) {
    if (const auto feature = hull_feature_touch(boundary.hull, capsule))
        return {false, true,
                PartitionHit{boundary.authored_origin + boundary.rotation * feature->point,
                             boundary.rotation * feature->normal, 0, feature->face}};
    InitialCapsuleContact result;
    for (const auto& face : boundary.faces()) {
        const auto normal = to_vec(face.normal);
        const auto anchor = boundary.hull.face_anchors[face.feature_id];
        const double reach = capsule.radius * std::sqrt(dot(normal, normal)) +
                             capsule.half_length * std::abs(dot(normal, capsule.direction));
        const double gap = signed_offset(normal, capsule.center, anchor) - reach;
        if (gap > 0)
            return {true, true, std::nullopt};
        if (gap == 0) {
            result.excludes_penetration = true;
            if (!result.touch)
                if (const auto point = tangent_witness(boundary, capsule, face))
                    result.touch = PartitionHit{boundary.authored_origin + boundary.rotation * *point,
                                                boundary.rotation * normal.Normalized(), 0, face.feature_id};
        }
    }
    return result;
}

std::optional<PartitionHit> cast_capsule(const HullBoundary& boundary, const khaoz_query& request) {
    const auto inverse = boundary.rotation.Conjugated();
    const auto rotation = inverse * to_quat(request.pose.orientation).Normalized();
    const auto origin = to_vec(request.pose.position);
    const auto start = JPH::Mat44::sRotationTranslation(rotation, inverse * (origin - boundary.center));
    const auto initial = initial_contact(boundary, {inverse * (origin - boundary.authored_origin), start.GetColumn3(1),
                                                    request.radius, 0.5f * request.length});
    const bool penetration = request.kind == KHAOZ_QUERY_CAPSULE_PENETRATION;
    if (penetration && initial.excludes_penetration)
        return std::nullopt;
    if (!penetration) {
        if (initial.touch)
            return initial.touch;
        if (request.max_distance == 0 && initial.separates)
            return std::nullopt;
    }

    JPH::SphereShape sphere(request.radius);
    std::optional<JPH::CapsuleShape> capsule;
    if (request.length > 0)
        capsule.emplace(0.5f * request.length, request.radius);
    const auto& shape =
        capsule ? static_cast<const JPH::ConvexShape&>(*capsule) : static_cast<const JPH::ConvexShape&>(sphere);
    JPH::ConvexShape::SupportBuffer buffer;
    const auto* support = shape.GetSupportFunction(JPH::ConvexShape::ESupportMode::Default, buffer, JPH::Vec3::sOne());
    const HullSupport hull(boundary.hull.points);
    const JPH::ShapeCastSettings settings;
    const auto motion = penetration ? JPH::Vec3::sZero() : inverse * to_vec(request.direction) * request.max_distance;
    JPH::EPAPenetrationDepth query;
    float fraction = 1;
    JPH::Vec3 first, second, axis;
    if (!query.CastShape(start, motion, settings.mCollisionTolerance, settings.mPenetrationTolerance, *support, hull,
                         support->GetConvexRadius(), 0, true, fraction, first, second, axis))
        return std::nullopt;
    const auto normal = -axis.NormalizedOr(JPH::Vec3::sZero());
    const double depth = signed_offset(normal, second, first);
    const float distance = penetration ? float(depth) : fraction * request.max_distance;
    if (penetration ? distance <= 0 : request.max_distance == 0 && depth < 0)
        return std::nullopt;
    return PartitionHit{boundary.center + boundary.rotation * second, boundary.rotation * normal, distance,
                        nearest_feature(boundary, normal)};
}

} // namespace

std::optional<PartitionHit> query_partitioned_hull(const JPH::Body& body, const RepresentedGeometry& geometry,
                                                   uint32_t leaf_id, const khaoz_query& request) {
    const auto& leaf = geometry.leaves[leaf_id];
    const auto rotation = body.GetRotation();
    const auto center = body.GetCenterOfMassPosition() + rotation * leaf.position_com;
    const auto orientation = rotation * leaf.rotation;
    const HullBoundary boundary{geometry, geometry.partitions.at(leaf_id), center,
                                center - orientation * leaf.solver->GetCenterOfMass(), orientation};
    // Query the outer convex support instead of selecting from the private partition surfaces.
    return request.kind == KHAOZ_QUERY_RAY ? raycast(boundary, request) : cast_capsule(boundary, request);
}

} // namespace khaoz::physics
