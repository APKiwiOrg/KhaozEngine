#include "physics/shapes/hull_feature_touch.hpp"

#include <cmath>

namespace khaoz::physics {
namespace {

struct FeatureSearch {
    const HullContactFrame& capsule;
    std::vector<ExactVector> points;

    HullFeatureContact contact(const ExactVector& delta, const ExactVector& point, const Dyadic& denominator,
                               uint32_t face) const {
        const auto squared = dot(delta, delta);
        const auto radius = capsule.radius * denominator;
        const auto residual = radius * radius - squared;
        if (residual.sign() < 0)
            return {{}, {}, face, 0, true, dot(delta, capsule.motion).sign() < 0};
        const auto divisor = capsule.scale * denominator;
        // Rationalize radius minus distance so rounding the square root cannot erase a one-step overlap.
        const auto depth =
            residual.divided_by(radius * divisor) / (1.0f + std::sqrt(squared.divided_by(radius * radius)));
        return {capsule.world_point(point, denominator), capsule.world_normal(delta), face, depth, false, false};
    }

    bool supports(const ExactVector& delta, const ExactVector& anchor) const {
        for (const auto& vertex : points)
            if (dot(delta, vertex - anchor).sign() > 0)
                return false;
        return true;
    }
};

struct EdgeSearch {
    const FeatureSearch& search;
    uint32_t face;
    const ExactVector& start;
    ExactVector along, offset;

    std::optional<HullFeatureContact> witness(const Dyadic& axis_parameter, const Dyadic& edge_parameter,
                                              const Dyadic& denominator) const {
        if (denominator.sign() <= 0 || axis_parameter.sign() < 0 || edge_parameter.sign() < 0 ||
            (denominator - axis_parameter).sign() < 0 || (denominator - edge_parameter).sign() < 0)
            return {};
        const auto& axis = search.capsule.axis;
        const auto delta = offset * denominator + axis * axis_parameter - along * edge_parameter;
        if (!delta.x.sign() && !delta.y.sign() && !delta.z.sign())
            return {};
        const auto axial = dot(delta, axis);
        if ((axial.sign() > 0 && axis_parameter.sign() != 0) ||
            (axial.sign() < 0 && (denominator - axis_parameter).sign() != 0))
            return {};
        const auto edge_rate = dot(delta, along);
        if ((edge_rate.sign() < 0 && edge_parameter.sign() != 0) ||
            (edge_rate.sign() > 0 && (denominator - edge_parameter).sign() != 0))
            return {};
        const auto& anchor = edge_rate.sign() > 0 ? start + along : start;
        if (!search.supports(delta, anchor))
            return {};
        return search.contact(delta, start * denominator + along * edge_parameter, denominator, face);
    }

    std::optional<HullFeatureContact> find() const {
        const Dyadic zero, one(1.f);
        const auto& axis = search.capsule.axis;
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
        return witness(uv * vw - vv * uw, uu * vw - uv * uw, uu * vv - uv * uv);
    }
};

} // namespace

std::optional<HullFeatureContact> hull_feature_contact(const PartitionedHull& hull, const HullContactFrame& capsule) {
    FeatureSearch search{capsule, {}};
    auto& points = search.points;
    points.reserve(hull.authored_points.size());
    for (const auto point : hull.authored_points)
        points.push_back(exact(point) * capsule.scale);

    const auto end = capsule.from + capsule.axis;
    std::vector<uint32_t> visible;
    for (uint32_t face = 0; face < hull.polygons.size(); ++face) {
        const auto& polygon = hull.polygons[face];
        const auto& anchor = points[polygon[0]];
        const auto normal = cross(points[polygon[1]] - anchor, points[polygon[2]] - anchor);
        const auto start_gap = dot(normal, capsule.from - anchor);
        const auto end_gap = dot(normal, end - anchor);
        if (start_gap.sign() <= 0 && end_gap.sign() <= 0)
            continue;
        visible.push_back(face);
        const bool use_start = (end_gap - start_gap).sign() >= 0;
        const auto& gap = use_start ? start_gap : end_gap;
        if (gap.sign() <= 0)
            continue;
        const auto& tip = use_start ? capsule.from : end;
        const auto nn = dot(normal, normal);
        if ((gap * gap - capsule.radius * capsule.radius * nn).sign() > 0 && dot(normal, capsule.motion).sign() >= 0)
            return HullFeatureContact{{}, {}, face, 0, true, false};
        bool inside = true;
        for (size_t i = 0; inside && i < polygon.size(); ++i) {
            const auto& p = points[polygon[i]];
            const auto& q = points[polygon[(i + 1) % polygon.size()]];
            inside = dot(cross(q - p, tip - p), normal).sign() >= 0;
        }
        if (inside) {
            const auto delta = normal * gap;
            return search.contact(delta, tip * nn - delta, nn, face);
        }
    }
    // A closest exterior vertex or edge is incident to a supporting face visible from the capsule axis.
    for (const auto face : visible) {
        const auto& polygon = hull.polygons[face];
        for (size_t i = 0; i < polygon.size(); ++i) {
            const auto& start = points[polygon[i]];
            const auto& finish = points[polygon[(i + 1) % polygon.size()]];
            const EdgeSearch edge{search, face, start, finish - start, capsule.from - start};
            if (const auto hit = edge.find())
                return hit;
        }
    }
    return {};
}

} // namespace khaoz::physics
