#pragma once

#include "khaoz/khaoz_shapes.h"

#include <Jolt/Jolt.h>
#include <Jolt/Math/DVec3.h>

#include <span>
#include <vector>

namespace khaoz::physics {

class HullCorrespondence {
  public:
    explicit HullCorrespondence(JPH::Vec3Arg center);
    double vertex_error(khaoz_vec3 authored, JPH::Vec3Arg centered_vertex) const;
    void add_face(std::span<const khaoz_geometry_vertex> vertices, std::span<const uint32_t> winding);
    double solid_error(khaoz_vec3 authored) const;

  private:
    struct RoundedVector;

    struct Triangle {
        JPH::DVec3 a, b, c;

        RoundedVector blend_between_edges(double toward_edge, double along_edge) const;
        double boundary_distance(const RoundedVector& point) const;
        double solid_distance(const RoundedVector& point, JPH::DVec3Arg apex) const;
    };

    JPH::DVec3 center_;
    JPH::DVec3 apex_ = JPH::DVec3::sZero();
    std::vector<Triangle> triangles_;
};

} // namespace khaoz::physics
