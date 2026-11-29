#pragma once

#include "physics/shapes/dyadic.hpp"
#include "physics/shapes/shape_store.hpp"

namespace khaoz::physics {

struct ExactVector {
    Dyadic x, y, z;
};

ExactVector exact(JPH::Vec3Arg point);
ExactVector operator+(const ExactVector& a, const ExactVector& b);
ExactVector operator-(const ExactVector& a, const ExactVector& b);
ExactVector operator*(const ExactVector& a, const Dyadic& b);
Dyadic dot(const ExactVector& a, const ExactVector& b);
ExactVector cross(const ExactVector& a, const ExactVector& b);
struct ExactRotation {
    explicit ExactRotation(JPH::QuatArg q);
    ExactVector forward(const ExactVector& v) const;
    ExactVector inverse(const ExactVector& v) const;
    Dyadic norm;

  private:
    ExactVector axis_;
    Dyadic w_;
    ExactVector rotate(const ExactVector& v, const Dyadic& w) const;
};

struct HullContactFrame {
    ExactVector from, axis, motion;
    Dyadic radius, scale;
    ExactRotation body, leaf;
    ExactVector query_position;
    JPH::Vec3 world_point(const ExactVector& point, const Dyadic& denominator) const;
    JPH::Vec3 world_normal(const ExactVector& normal) const;
};

HullContactFrame hull_contact_frame(const JPH::Body& body, const PartitionedBody& installed,
                                    const PartitionedHull& hull, const khaoz_query& request);

} // namespace khaoz::physics
