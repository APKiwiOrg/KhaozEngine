#include "physics/shapes/hull_feature_touch.hpp"

#include "physics/shapes/dyadic.hpp"

#include <array>
#include <limits>

namespace khaoz::physics {
namespace {

struct ExactVector {
    Dyadic x, y, z;
};

ExactVector exact(JPH::Vec3Arg point) { return {Dyadic(point.GetX()), Dyadic(point.GetY()), Dyadic(point.GetZ())}; }

ExactVector operator+(const ExactVector& a, const ExactVector& b) { return {a.x + b.x, a.y + b.y, a.z + b.z}; }
ExactVector operator-(const ExactVector& a, const ExactVector& b) { return {a.x - b.x, a.y - b.y, a.z - b.z}; }
ExactVector operator*(const ExactVector& a, const Dyadic& b) { return {a.x * b, a.y * b, a.z * b}; }
Dyadic dot(const ExactVector& a, const ExactVector& b) { return a.x * b.x + a.y * b.y + a.z * b.z; }

JPH::Vec3 divided(const ExactVector& vector, const Dyadic& divisor) {
    return {vector.x.divided_by(divisor), vector.y.divided_by(divisor), vector.z.divided_by(divisor)};
}

struct ContactSearch {
    const PartitionedHull& hull;
    const HullEdge& edge;
    const ExactVector& axis;
    ExactVector start, along, offset;
    Dyadic radius;

    std::optional<HullFeatureTouch> witness(const Dyadic& axis_parameter, const Dyadic& edge_parameter,
                                            const Dyadic& denominator) const {
        if (denominator.sign() <= 0 || axis_parameter.sign() < 0 || edge_parameter.sign() < 0 ||
            (denominator - axis_parameter).sign() < 0 || (denominator - edge_parameter).sign() < 0)
            return {};
        const auto delta = offset * denominator + axis * axis_parameter - along * edge_parameter;
        const auto scaled_radius = radius * denominator;
        if ((dot(delta, delta) - scaled_radius * scaled_radius).sign() != 0)
            return {};
        const auto axial = dot(delta, axis);
        if ((axial.sign() > 0 && axis_parameter.sign() != 0) ||
            (axial.sign() < 0 && (denominator - axis_parameter).sign() != 0))
            return {};
        const auto point = start * denominator + along * edge_parameter;
        for (const auto vertex : hull.authored_points)
            if (dot(delta, exact(vertex) * denominator - point).sign() > 0)
                return {};
        return HullFeatureTouch{divided(point, denominator), divided(delta, scaled_radius), edge.face};
    }

    std::optional<HullFeatureTouch> find() const {
        const Dyadic zero, one(1.f);
        const auto uu = dot(axis, axis);
        const auto vv = dot(along, along);
        const auto uv = dot(axis, along);
        const auto uw = dot(axis, offset);
        const auto vw = dot(along, offset);
        for (const auto& end : {zero, one}) {
            for (const auto& vertex : {zero, one})
                if (const auto hit = witness(end, vertex, one))
                    return hit;
            if (const auto hit = witness(end * vv, vw + end * uv, vv))
                return hit;
            if (const auto hit = witness(end * uv - uw, end * uu, uu))
                return hit;
        }
        // The interior closest pair solves the two orthogonality equations with one positive denominator.
        return witness(uv * vw - vv * uw, uu * vw - uv * uw, uu * vv - uv * uv);
    }
};

bool outside_extents(JPH::Vec3Arg a, JPH::Vec3Arg b, JPH::Vec3Arg center, const std::array<double, 3>& extent) {
    for (int i = 0; i < 3; ++i) {
        const double gap = std::max(double(std::min(a[i], b[i])) - center[i], double(center[i]) - std::max(a[i], b[i]));
        if (gap > extent[size_t(i)])
            return true;
    }
    return false;
}

} // namespace

std::optional<HullFeatureTouch> hull_feature_touch(const PartitionedHull& hull, const CapsuleAxis& capsule) {
    const auto half_axis = exact(capsule.direction) * Dyadic(capsule.half_length);
    const auto axis = half_axis + half_axis;
    const auto from = exact(capsule.center) - half_axis;
    std::array<double, 3> extent{};
    for (int i = 0; i < 3; ++i)
        extent[size_t(i)] =
            std::nextafter(double(std::abs(capsule.direction[i])) * capsule.half_length + capsule.radius,
                           std::numeric_limits<double>::infinity());
    for (const auto& edge : hull.edges) {
        const auto a = hull.authored_points[edge.start];
        const auto b = hull.authored_points[edge.end];
        if (outside_extents(a, b, capsule.center, extent))
            continue;
        const auto start = exact(a);
        const ContactSearch search{hull, edge, axis, start, exact(b) - start, from - start, Dyadic(capsule.radius)};
        if (const auto hit = search.find())
            return hit;
    }
    return {};
}

} // namespace khaoz::physics
