#include "physics/shapes/shape_store.hpp"

#include "physics/shapes/authored_hull.hpp"
#include "physics/world/world.hpp"

#include <Jolt/Geometry/ConvexHullBuilder.h>
#include <Jolt/Physics/Collision/Shape/ConvexHullShape.h>
#include <Jolt/Physics/Collision/Shape/StaticCompoundShape.h>

#include <algorithm>
#include <cmath>
#include <limits>

namespace khaoz::physics {
namespace {

constexpr float hull_tolerance = 1.0e-6f;
constexpr float correspondence_limit = 0.001f;
constexpr auto vertices_per_pyramid = uint32_t(JPH::ConvexHullShape::cMaxPointsInHull - 1);

struct OuterFace {
    std::vector<uint32_t> winding;
    std::vector<uint32_t> sorted;
    JPH::Vec3 normal;
};

std::vector<OuterFace> outer_faces(const JPH::ConvexHullBuilder& builder, std::span<const khaoz_vec3> points,
                                   std::span<const uint32_t> corners, JPH::Vec3Arg apex) {
    std::vector<OuterFace> faces;
    faces.reserve(builder.GetFaces().size());
    for (const auto* face : builder.GetFaces()) {
        OuterFace outer{{}, {}, face->mNormal.NormalizedOr(JPH::Vec3::sZero())};
        const auto* edge = face->mFirstEdge;
        do {
            const auto* twin = edge->mNeighbourEdge;
            if (!twin || twin->mNeighbourEdge != edge || twin->mFace->mRemoved ||
                twin->mStartIdx != edge->mNextEdge->mStartIdx || twin->mNextEdge->mStartIdx != edge->mStartIdx)
                return {};
            outer.winding.push_back(corners[size_t(edge->mStartIdx)]);
            edge = edge->mNextEdge;
        } while (edge != face->mFirstEdge);
        if (outer.winding.size() < 3 || !outer.normal.IsNormalized())
            return {};
        const AuthoredPlane plane{points[outer.winding[0]], points[outer.winding[1]], points[outer.winding[2]]};
        if (plane.side(from_vec(apex)) != -1)
            return {};
        for (const auto index : outer.winding)
            if (plane.side(points[index]) != 0)
                return {};
        for (const auto point : points)
            if (plane.side(point) > 0)
                return {};
        outer.sorted = outer.winding;
        std::sort(outer.sorted.begin(), outer.sorted.end());
        if (std::adjacent_find(outer.sorted.begin(), outer.sorted.end()) != outer.sorted.end())
            return {};
        faces.push_back(std::move(outer));
    }
    std::sort(faces.begin(), faces.end(), [](const auto& a, const auto& b) { return a.sorted < b.sorted; });
    if (std::adjacent_find(faces.begin(), faces.end(),
                           [](const auto& a, const auto& b) { return a.sorted == b.sorted; }) != faces.end())
        return {};
    return faces;
}

bool append_pyramids(JPH::StaticCompoundShapeSettings& compound, std::span<const khaoz_vec3> points,
                     std::span<const uint32_t> winding, JPH::Vec3Arg apex, float& error) {
    std::vector<khaoz_vec3> vertices;
    JPH::ConvexHullShapeSettings settings;
    settings.mMaxConvexRadius = 0;
    settings.mHullTolerance = hull_tolerance;
    for (size_t first = 1; first + 1 < winding.size();) {
        const size_t last = std::min(first + vertices_per_pyramid - 2, winding.size() - 1);
        vertices.clear();
        vertices.push_back(from_vec(apex));
        vertices.push_back(points[winding.front()]);
        for (size_t index = first; index <= last; ++index)
            vertices.push_back(points[winding[index]]);
        settings.mPoints.clear();
        for (const auto vertex : vertices)
            settings.mPoints.push_back(to_vec(vertex));
        settings.ClearCachedResult();
        const auto result = settings.Create();
        if (!result.IsValid())
            return false;
        const auto* piece = static_cast<const JPH::ConvexHullShape*>(result.Get().GetPtr());
        RepresentedGeometry audit;
        if (piece->GetNumPoints() != vertices.size() || !audit_hull(*piece, vertices, audit, error))
            return false;
        compound.AddShape(JPH::Vec3::sZero(), JPH::Quat::sIdentity(), piece);
        first = last;
    }
    return true;
}

bool audit_placements(const JPH::StaticCompoundShape& root, float& error) {
    float placement_error = 0;
    for (uint32_t index = 0; index < root.GetNumSubShapes(); ++index) {
        const auto& child = root.GetSubShape(index);
        const auto shift = root.GetCenterOfMass() + child.GetPositionCOM() - child.mShape->GetCenterOfMass();
        const float drift = shift.Length();
        if (!std::isfinite(drift) || child.GetRotation() != JPH::Quat::sIdentity())
            return false;
        placement_error = std::max(placement_error, drift);
    }
    error += placement_error + hull_tolerance;
    return error <= correspondence_limit;
}

} // namespace

PartitionedHullCook cook_partitioned_hull(std::span<const khaoz_vec3> points, RepresentedGeometry& geometry) {
    if (points.size() > size_t(std::numeric_limits<int>::max()))
        return {};
    const auto corners = authored_hull_corners(points);
    if (corners.size() < 4)
        return {};
    if (corners.size() <= JPH::ConvexHullShape::cMaxPointsInHull) {
        std::vector<khaoz_vec3> stock;
        stock.reserve(corners.size());
        for (const auto index : corners)
            stock.push_back(points[index]);
        return {{}, 0, std::move(stock)};
    }
    JPH::ConvexHullBuilder::Positions positions;
    positions.reserve(corners.size());
    for (const auto index : corners)
        positions.push_back(to_vec(points[index]));
    JPH::ConvexHullBuilder builder(positions);
    const char* build_error = nullptr;
    if (builder.Initialize(int(corners.size()), 0, build_error) != JPH::ConvexHullBuilder::EResult::Success)
        return {};
    JPH::Vec3 apex;
    float volume = 0;
    builder.GetCenterOfMassAndVolume(apex, volume);
    if (!finite(from_vec(apex)) || !std::isfinite(volume) || volume <= 0)
        return {};
    const auto faces = outer_faces(builder, points, corners, apex);
    if (faces.size() < 4)
        return {};

    // Pyramids from one interior point meet only on shared cuts and cover the outer hull.
    JPH::StaticCompoundShapeSettings compound;
    float error = 0;
    for (const auto& face : faces)
        if (!append_pyramids(compound, points, face.winding, apex, error))
            return {};
    const auto result = compound.Create();
    if (!result.IsValid())
        return {};
    const auto* shape = static_cast<const JPH::StaticCompoundShape*>(result.Get().GetPtr());
    if (!audit_placements(*shape, error))
        return {};

    const auto leaf = uint32_t(geometry.leaves.size());
    if (faces.size() > UINT32_MAX || geometry.faces.size() > UINT32_MAX - faces.size())
        return {};
    auto& boundary = geometry.partitions[leaf];
    boundary.first_face = uint32_t(geometry.faces.size());
    boundary.face_count = uint32_t(faces.size());
    boundary.face_anchors.reserve(faces.size());
    std::vector<uint32_t> vertex_ids(points.size(), UINT32_MAX);
    const auto center = shape->GetCenterOfMass();
    for (uint32_t feature = 0; feature < faces.size(); ++feature) {
        const auto& face = faces[feature];
        if (face.winding.size() > UINT32_MAX - geometry.vertices.size())
            return {};
        boundary.vertex_entries += uint32_t(face.winding.size());
        boundary.face_anchors.push_back(to_vec(points[face.winding.front()]));
        geometry.faces.push_back(
            {leaf, feature, uint32_t(geometry.vertices.size()), uint32_t(face.winding.size()), from_vec(face.normal)});
        for (const auto index : face.winding) {
            const auto local = to_vec(points[index]) - center;
            geometry.vertices.push_back({index, from_vec(local)});
            if (vertex_ids[index] == UINT32_MAX) {
                vertex_ids[index] = uint32_t(boundary.points.size());
                boundary.authored_points.push_back(to_vec(points[index]));
                boundary.points.push_back(local);
            }
        }
        for (size_t i = 0; i < face.winding.size(); ++i) {
            const auto a = face.winding[i];
            const auto b = face.winding[(i + 1) % face.winding.size()];
            if (a < b)
                boundary.edges.push_back({vertex_ids[a], vertex_ids[b], feature});
        }
    }
    return {shape, error, {}};
}

} // namespace khaoz::physics
