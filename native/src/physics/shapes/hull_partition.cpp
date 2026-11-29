#include "physics/shapes/shape_store.hpp"

#include "physics/world/world.hpp"

#include <Jolt/Geometry/ConvexHullBuilder.h>
#include <Jolt/Physics/Collision/Shape/ConvexHullShape.h>
#include <Jolt/Physics/Collision/Shape/StaticCompoundShape.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>
#include <optional>

namespace khaoz::physics {
namespace {

constexpr float hull_tolerance = 1.0e-6f;
constexpr float correspondence_limit = 0.001f;
constexpr auto vertices_per_pyramid = uint32_t(JPH::ConvexHullShape::cMaxPointsInHull - 1);

using ExactVector = std::array<double, 3>;

struct Sum {
    double value;
    double residual;
};

Sum two_sum(double first, double second) {
    const double value = first + second;
    const double back = value - first;
    return {value, (first - (value - back)) + (second - back)};
}

std::optional<ExactVector> exact_offset(JPH::Vec3Arg point, JPH::Vec3Arg anchor) {
    ExactVector offset{};
    for (int axis = 0; axis < 3; ++axis) {
        const auto component = two_sum(point[axis], -double(anchor[axis]));
        if (component.residual != 0)
            return std::nullopt;
        offset[size_t(axis)] = component.value;
    }
    return offset;
}

class DeterminantExpansion {
  public:
    void product(const ExactVector& factors) {
        // Triple products of binary32 offsets stay inside binary64's normal exponent range.
        const double pair = factors[0] * factors[1];
        const double tail = std::fma(factors[0], factors[1], -pair);
        append_product(pair, factors[2]);
        append_product(tail, factors[2]);
    }

    int sign() const { return size_ == 0 ? 0 : (terms_[size_ - 1] > 0 ? 1 : -1); }

  private:
    void append_product(double first, double second) {
        const double product = first * second;
        add(std::fma(first, second, -product));
        add(product);
    }

    // Grow a nonoverlapping expansion so its largest surviving term determines the exact sign.
    void add(double incoming) {
        size_t next = 0;
        for (size_t i = 0; i < size_; ++i) {
            const auto sum = two_sum(incoming, terms_[i]);
            if (sum.residual != 0)
                terms_[next++] = sum.residual;
            incoming = sum.value;
        }
        if (incoming != 0)
            terms_[next++] = incoming;
        size_ = next;
    }

    std::array<double, 24> terms_{};
    size_t size_ = 0;
};

struct ExactFacet {
    JPH::Vec3 anchor;
    ExactVector first;
    ExactVector second;

    std::optional<int> side(JPH::Vec3Arg point) const {
        const auto offset = exact_offset(point, anchor);
        if (!offset)
            return std::nullopt;
        DeterminantExpansion determinant;
        for (size_t axis = 0; axis < 3; ++axis) {
            const size_t next = (axis + 1) % 3;
            const size_t last = (axis + 2) % 3;
            determinant.product({first[axis], second[next], (*offset)[last]});
            determinant.product({-first[axis], second[last], (*offset)[next]});
        }
        return determinant.sign();
    }
};

struct OuterFace {
    std::vector<uint32_t> winding;
    std::vector<uint32_t> sorted;
    JPH::Vec3 normal;
    ExactFacet plane;
};

std::vector<OuterFace> outer_faces(const JPH::ConvexHullBuilder& builder, std::span<const khaoz_vec3> points,
                                   JPH::Vec3Arg apex) {
    std::vector<OuterFace> faces;
    faces.reserve(builder.GetFaces().size());
    for (const auto* face : builder.GetFaces()) {
        OuterFace outer{{}, {}, face->mNormal.NormalizedOr(JPH::Vec3::sZero()), {}};
        const auto* edge = face->mFirstEdge;
        do {
            const auto* twin = edge->mNeighbourEdge;
            if (!twin || twin->mNeighbourEdge != edge || twin->mFace->mRemoved ||
                twin->mStartIdx != edge->mNextEdge->mStartIdx || twin->mNextEdge->mStartIdx != edge->mStartIdx)
                return {};
            outer.winding.push_back(uint32_t(edge->mStartIdx));
            edge = edge->mNextEdge;
        } while (edge != face->mFirstEdge);
        if (outer.winding.size() < 3 || !outer.normal.IsNormalized())
            return {};
        const auto anchor = to_vec(points[outer.winding.front()]);
        const auto first = exact_offset(to_vec(points[outer.winding[1]]), anchor);
        const auto second = exact_offset(to_vec(points[outer.winding[2]]), anchor);
        if (!first || !second)
            return {};
        outer.plane = {anchor, *first, *second};
        if (outer.plane.side(apex) != -1)
            return {};
        for (const auto index : outer.winding)
            if (outer.plane.side(to_vec(points[index])) != 0)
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

constexpr size_t stock_point_limit = JPH::ConvexHullShape::cMaxPointsInHull;

std::vector<khaoz_vec3> distinct_stock_points(std::span<const khaoz_vec3> points) {
    std::vector<khaoz_vec3> distinct;
    distinct.reserve(stock_point_limit);
    for (const auto point : points) {
        if (std::any_of(distinct.begin(), distinct.end(), [point](khaoz_vec3 candidate) {
                return candidate.x == point.x && candidate.y == point.y && candidate.z == point.z;
            }))
            continue;
        if (distinct.size() == stock_point_limit)
            return {};
        distinct.push_back(point);
    }
    return distinct;
}

struct HullInputAudit {
    std::vector<khaoz_vec3> possibly_extreme;
    bool exact_boundary = true;
};

std::optional<HullInputAudit> audit_input(std::span<const khaoz_vec3> points, std::span<const OuterFace> faces) {
    std::vector<bool> boundary(points.size());
    for (const auto& face : faces)
        for (const auto vertex : face.winding)
            boundary[vertex] = true;

    HullInputAudit result;
    for (size_t i = 0; i < points.size(); ++i) {
        const auto point = to_vec(points[i]);
        bool strictly_inside = true;
        for (const auto& face : faces) {
            const auto side = face.plane.side(point);
            if (!side)
                return std::nullopt;
            if (*side > 0) {
                if (boundary[i])
                    return std::nullopt;
                result.exact_boundary = false;
            }
            if (*side >= 0)
                strictly_inside = false;
        }
        if (!strictly_inside)
            result.possibly_extreme.push_back(points[i]);
    }
    return result;
}

bool forms_corner(const ExactVector& first, const ExactVector& second) {
    for (size_t axis = 0; axis < 3; ++axis) {
        const size_t next = (axis + 1) % 3;
        const double a = first[axis] * second[next];
        const double b = first[next] * second[axis];
        if (a != b || std::fma(first[axis], second[next], -a) != std::fma(first[next], second[axis], -b))
            return true;
    }
    return false;
}

std::optional<std::vector<khaoz_vec3>> extreme_points(std::span<const khaoz_vec3> points,
                                                      std::span<const OuterFace> faces) {
    std::vector<bool> corners(points.size());
    for (const auto& face : faces) {
        const auto& winding = face.winding;
        for (size_t index = 0; index < winding.size(); ++index) {
            const uint32_t vertex = winding[index];
            if (corners[vertex])
                continue;
            const auto anchor = to_vec(points[vertex]);
            const auto prev =
                exact_offset(to_vec(points[winding[(index + winding.size() - 1) % winding.size()]]), anchor);
            const auto next = exact_offset(to_vec(points[winding[(index + 1) % winding.size()]]), anchor);
            if (!prev || !next)
                return std::nullopt;
            corners[vertex] = forms_corner(*prev, *next);
        }
    }
    std::vector<khaoz_vec3> extremes;
    for (size_t index = 0; index < points.size(); ++index)
        if (corners[index])
            extremes.push_back(points[index]);
    return extremes;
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
    auto distinct = distinct_stock_points(points);
    if (!distinct.empty())
        return {{}, 0, std::move(distinct)};
    if (points.size() > size_t(std::numeric_limits<int>::max()))
        return {};
    JPH::ConvexHullBuilder::Positions positions;
    positions.reserve(points.size());
    for (const auto point : points)
        positions.push_back(to_vec(point));
    JPH::ConvexHullBuilder builder(positions);
    const char* build_error = nullptr;
    // The builder proposes faces. The exact support-plane audit classifies the authored hull.
    if (builder.Initialize(int(points.size()), 0, build_error) != JPH::ConvexHullBuilder::EResult::Success)
        return {};
    JPH::Vec3 apex;
    float volume = 0;
    builder.GetCenterOfMassAndVolume(apex, volume);
    if (!finite(from_vec(apex)) || !std::isfinite(volume) || volume <= 0)
        return {};
    const auto faces = outer_faces(builder, points, apex);
    if (faces.size() < 4)
        return {};

    const auto audit = audit_input(points, faces);
    if (!audit)
        return {};
    // A strictly interior point of this verified inner hull cannot extend the authored hull.
    auto stock_points = distinct_stock_points(audit->possibly_extreme);
    if (!stock_points.empty())
        return {{}, 0, std::move(stock_points)};
    if (!audit->exact_boundary)
        return {};

    auto extremes = extreme_points(points, faces);
    if (!extremes || extremes->size() < 4)
        return {};
    stock_points = distinct_stock_points(*extremes);
    if (!stock_points.empty())
        return {{}, 0, std::move(stock_points)};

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
    std::vector<bool> used(points.size());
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
            if (!used[index]) {
                boundary.points.push_back(local);
                used[index] = true;
            }
        }
    }
    return {shape, error, {}};
}

} // namespace khaoz::physics
