#include "physics/shapes/hull_correspondence.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

namespace khaoz::physics {
namespace {

JPH::DVec3 promote(khaoz_vec3 point) { return {point.x, point.y, point.z}; }

double coordinate_scale(JPH::DVec3Arg value) {
    return std::max({std::abs(value.GetX()), std::abs(value.GetY()), std::abs(value.GetZ())});
}

double upper_distance(double distance, double scale) {
    // Three affine blends, translation and the norm need fewer than 32 double rounding units at this scale.
    return std::nextafter(distance + 32 * std::numeric_limits<double>::epsilon() * scale,
                          std::numeric_limits<double>::infinity());
}

JPH::DVec3 blend(JPH::DVec3Arg a, JPH::DVec3Arg b, double t) { return (1 - t) * a + t * b; }

double segment_distance(JPH::DVec3Arg point, JPH::DVec3Arg a, JPH::DVec3Arg b) {
    const auto edge = b - a;
    const double length_squared = edge.LengthSq();
    const double t = length_squared > 0 ? std::clamp((point - a).Dot(edge) / length_squared, 0.0, 1.0) : 0;
    return (point - blend(a, b, t)).Length();
}

} // namespace

HullCorrespondence::HullCorrespondence(JPH::Vec3Arg center) : center_(center) {}

double HullCorrespondence::vertex_error(khaoz_vec3 authored, JPH::Vec3Arg centered_vertex) const {
    const auto point = promote(authored);
    const auto vertex = JPH::DVec3(centered_vertex);
    const auto scale = std::max({coordinate_scale(point), coordinate_scale(center_), coordinate_scale(vertex)});
    return upper_distance((point - center_ - vertex).Length(), scale);
}

void HullCorrespondence::add_face(std::span<const khaoz_geometry_vertex> vertices, std::span<const uint32_t> winding) {
    const auto first = promote(vertices[winding.front()].position);
    if (triangles_.empty())
        apex_ = first;
    auto previous = promote(vertices[winding[1]].position);
    vertex_scale_ = std::max({vertex_scale_, coordinate_scale(first), coordinate_scale(previous)});
    for (size_t i = 2; i < winding.size(); ++i) {
        const auto next = promote(vertices[winding[i]].position);
        vertex_scale_ = std::max(vertex_scale_, coordinate_scale(next));
        triangles_.push_back({first, previous, next});
        previous = next;
    }
}

JPH::DVec3 HullCorrespondence::Triangle::blend_between_edges(double toward_edge, double along_edge) const {
    return blend(a, blend(b, c, along_edge), toward_edge);
}

double HullCorrespondence::Triangle::boundary_distance(JPH::DVec3Arg point) const {
    const auto ab = b - a;
    const auto ac = c - a;
    const auto normal = ab.Cross(ac);
    const auto offset = point - a;
    const double area_squared = normal.LengthSq();
    if (area_squared > 0) {
        const double toward_b = offset.Cross(ac).Dot(normal) / area_squared;
        const double toward_c = ab.Cross(offset).Dot(normal) / area_squared;
        const double toward_edge = toward_b + toward_c;
        if (toward_b >= 0 && toward_c >= 0 && toward_edge <= 1) {
            const double along_edge = toward_edge > 0 ? toward_c / toward_edge : 0;
            return (point - blend_between_edges(toward_edge, along_edge)).Length();
        }
    }
    return std::min({segment_distance(point, a, b), segment_distance(point, b, c), segment_distance(point, c, a)});
}

double HullCorrespondence::Triangle::solid_distance(JPH::DVec3Arg point, JPH::DVec3Arg apex) const {
    const auto from_apex_a = a - apex;
    const auto from_apex_b = b - apex;
    const auto from_apex_c = c - apex;
    const auto from_apex_point = point - apex;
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
            return (point - blend(apex, blend_between_edges(toward_edge, along_edge), toward_face)).Length();
        }
    }
    return boundary_distance(point);
}

double HullCorrespondence::solid_error(khaoz_vec3 authored) const {
    const auto point = promote(authored);
    const auto local = point - center_;
    const auto scale = std::max({coordinate_scale(point), coordinate_scale(center_), vertex_scale_});
    const double roundoff = upper_distance(0, scale);
    double closest = (local - apex_).Length();
    // A face triangle and a hull vertex span an inscribed tetrahedron, so each blended witness bounds solid distance.
    for (const auto& triangle : triangles_) {
        closest = std::min(closest, triangle.solid_distance(local, apex_));
        if (closest <= roundoff)
            break;
    }
    return upper_distance(closest, scale);
}

} // namespace khaoz::physics
