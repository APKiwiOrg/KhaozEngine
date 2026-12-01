#include "physics/shapes/hull_correspondence.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>

namespace khaoz::physics {
namespace {

JPH::DVec3 promote(khaoz_vec3 point) { return {point.x, point.y, point.z}; }

constexpr double infinity = std::numeric_limits<double>::infinity();

double add_upper(double left, double right) {
    const double sum = left + right;
    return left == 0 || right == 0 ? sum : std::nextafter(sum, infinity);
}

double multiply_upper(double value, double factor) {
    return value == 0 || factor == 0 ? 0 : std::nextafter(value * factor, infinity);
}

struct RoundedCoordinate {
    double value;
    double error = 0;

    RoundedCoordinate plus(RoundedCoordinate other) const {
        double large = value;
        double small = other.value;
        if (std::abs(small) > std::abs(large))
            std::swap(large, small);
        const double sum = large + small;
        // FastTwoSum recovers the exact rounding residual with the larger operand first.
        const double residual = small - (sum - large);
        return {sum, add_upper(add_upper(error, other.error), std::abs(residual))};
    }

    RoundedCoordinate minus(RoundedCoordinate other) const { return plus({-other.value, other.error}); }

    RoundedCoordinate scaled(double factor) const {
        const double product = value * factor;
        // Round the FMA residual outward, including when the residual itself underflows.
        const double residual = value == 0 ? 0 : std::nextafter(std::abs(std::fma(value, factor, -product)), infinity);
        return {product, add_upper(multiply_upper(error, factor), residual)};
    }
};

} // namespace

struct HullCorrespondence::RoundedVector {
    std::array<RoundedCoordinate, 3> axes;

    static RoundedVector exact(JPH::DVec3Arg point) {
        return {{RoundedCoordinate{point.GetX()}, RoundedCoordinate{point.GetY()}, RoundedCoordinate{point.GetZ()}}};
    }

    JPH::DVec3 estimate() const { return {axes[0].value, axes[1].value, axes[2].value}; }

    RoundedVector minus(const RoundedVector& other) const {
        RoundedVector result{};
        for (size_t axis = 0; axis < axes.size(); ++axis)
            result.axes[axis] = axes[axis].minus(other.axes[axis]);
        return result;
    }

    RoundedVector blend(const RoundedVector& other, double t) const {
        if (t == 0)
            return *this;
        if (t == 1)
            return other;
        RoundedVector result{};
        for (size_t axis = 0; axis < axes.size(); ++axis)
            result.axes[axis] = axes[axis].plus(other.axes[axis].minus(axes[axis]).scaled(t));
        return result;
    }

    double distance_to(const RoundedVector& other) const {
        const auto difference = minus(other);
        std::array<double, 3> magnitudes{};
        for (size_t axis = 0; axis < axes.size(); ++axis)
            magnitudes[axis] = add_upper(std::abs(difference.axes[axis].value), difference.axes[axis].error);
        const auto [x, y, z] = magnitudes;
        if (y == 0 && z == 0)
            return x;
        if (x == 0 && z == 0)
            return y;
        if (x == 0 && y == 0)
            return z;
        const double squared = add_upper(add_upper(multiply_upper(x, x), multiply_upper(y, y)), multiply_upper(z, z));
        return std::nextafter(std::sqrt(squared), infinity);
    }

    double segment_distance(JPH::DVec3Arg a, JPH::DVec3Arg b) const {
        const auto edge = b - a;
        const double length_squared = edge.LengthSq();
        const double t = length_squared > 0 ? std::clamp((estimate() - a).Dot(edge) / length_squared, 0.0, 1.0) : 0;
        return distance_to(exact(a).blend(exact(b), t));
    }
};

HullCorrespondence::HullCorrespondence(JPH::Vec3Arg center) : center_(center) {}

double HullCorrespondence::vertex_error(khaoz_vec3 authored, JPH::Vec3Arg centered_vertex) const {
    const auto local = RoundedVector::exact(promote(authored)).minus(RoundedVector::exact(center_));
    return local.distance_to(RoundedVector::exact(JPH::DVec3(centered_vertex)));
}

void HullCorrespondence::add_face(std::span<const khaoz_geometry_vertex> vertices, std::span<const uint32_t> winding) {
    const auto first = promote(vertices[winding.front()].position);
    if (triangles_.empty())
        apex_ = first;
    auto previous = promote(vertices[winding[1]].position);
    for (size_t i = 2; i < winding.size(); ++i) {
        const auto next = promote(vertices[winding[i]].position);
        triangles_.push_back({first, previous, next});
        previous = next;
    }
}

HullCorrespondence::RoundedVector HullCorrespondence::Triangle::blend_between_edges(double toward_edge,
                                                                                    double along_edge) const {
    return RoundedVector::exact(a).blend(RoundedVector::exact(b).blend(RoundedVector::exact(c), along_edge),
                                         toward_edge);
}

double HullCorrespondence::Triangle::boundary_distance(const RoundedVector& point) const {
    const auto ab = b - a;
    const auto ac = c - a;
    const auto normal = ab.Cross(ac);
    const auto offset = point.estimate() - a;
    const double area_squared = normal.LengthSq();
    if (area_squared > 0) {
        const double toward_b = offset.Cross(ac).Dot(normal) / area_squared;
        const double toward_c = ab.Cross(offset).Dot(normal) / area_squared;
        const double toward_edge = toward_b + toward_c;
        if (toward_b >= 0 && toward_c >= 0 && toward_edge <= 1) {
            const double along_edge = toward_edge > 0 ? toward_c / toward_edge : 0;
            return point.distance_to(blend_between_edges(toward_edge, along_edge));
        }
    }
    return std::min({point.segment_distance(a, b), point.segment_distance(b, c), point.segment_distance(c, a)});
}

double HullCorrespondence::Triangle::solid_distance(const RoundedVector& point, JPH::DVec3Arg apex) const {
    const auto from_apex_a = a - apex;
    const auto from_apex_b = b - apex;
    const auto from_apex_c = c - apex;
    const auto from_apex_point = point.estimate() - apex;
    const auto bc = from_apex_b.Cross(from_apex_c);
    const double determinant = from_apex_a.Dot(bc);
    if (determinant != 0) {
        const double toward_a = from_apex_point.Dot(bc) / determinant;
        const double toward_b = from_apex_point.Dot(from_apex_c.Cross(from_apex_a)) / determinant;
        const double toward_c = from_apex_point.Dot(from_apex_a.Cross(from_apex_b)) / determinant;
        const double edge_sum = toward_b + toward_c;
        const double toward_face = toward_a + edge_sum;
        if (toward_a >= 0 && toward_b >= 0 && toward_c >= 0 && toward_face <= 1) {
            const double toward_edge = toward_face > 0 ? edge_sum / toward_face : 0;
            const double along_edge = edge_sum > 0 ? toward_c / edge_sum : 0;
            return point.distance_to(
                RoundedVector::exact(apex).blend(blend_between_edges(toward_edge, along_edge), toward_face));
        }
    }
    return boundary_distance(point);
}

double HullCorrespondence::solid_error(khaoz_vec3 authored) const {
    const auto local = RoundedVector::exact(promote(authored)).minus(RoundedVector::exact(center_));
    double closest = local.distance_to(RoundedVector::exact(apex_));
    // The search chooses blend weights in [0, 1]. Only witness evaluation contributes to the error bound.
    for (const auto& triangle : triangles_) {
        closest = std::min(closest, triangle.solid_distance(local, apex_));
        if (closest == 0)
            break;
    }
    return closest;
}

} // namespace khaoz::physics
