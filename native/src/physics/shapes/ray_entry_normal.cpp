#include "physics/shapes/ray_entry_normal.hpp"

#include <Jolt/Geometry/Plane.h>
#include <Jolt/Physics/Body/Body.h>
#include <Jolt/Physics/Body/Body.inl>
#include <Jolt/Physics/Collision/Shape/BoxShape.h>
#include <Jolt/Physics/Collision/Shape/CompoundShape.h>
#include <Jolt/Physics/Collision/Shape/ConvexHullShape.h>
#include <Jolt/Physics/Collision/Shape/CylinderShape.h>
#include <Jolt/Physics/Collision/Shape/RotatedTranslatedShape.h>

#include <cmath>
#include <limits>

namespace khaoz::physics {
namespace {

double dot(JPH::Vec3Arg a, JPH::Vec3Arg b) {
    return double(a.GetX()) * b.GetX() + double(a.GetY()) * b.GetY() + double(a.GetZ()) * b.GetZ();
}

class EntryNormal {
  public:
    EntryNormal(const JPH::RayCast& ray, float fraction) : ray_(ray), fraction_(fraction) {}

    void plane(const JPH::Plane& surface, double minimum_opposition) {
        const auto normal = surface.GetNormal();
        const double constant = surface.GetConstant();
        const double opposition = -dot(normal, ray_.mDirection);
        if (opposition <= minimum_opposition)
            return;

        const double distance = dot(normal, ray_.mOrigin) + constant;
        const double scale = std::abs(constant) + dot(normal.Abs(), ray_.mOrigin.Abs()) +
                             fraction_ * dot(normal.Abs(), ray_.mDirection.Abs());
        // Bound the binary32 plane projections, hit fraction and reconstruction using their operand magnitudes.
        const double rounding = 8 * std::numeric_limits<float>::epsilon() * scale;
        if (std::abs(distance - fraction_ * opposition) <= rounding) {
            if (opposition > best_opposition_) {
                best_opposition_ = opposition;
                incident_ = normal;
            }
        } else if (best_opposition_ == 0) {
            const double entry = distance / opposition;
            if (entry > latest_entry_) {
                latest_entry_ = entry;
                limiting_ = normal;
            }
        }
    }

    JPH::Vec3 normal() const { return best_opposition_ > 0 ? incident_ : limiting_; }

  private:
    const JPH::RayCast& ray_;
    double fraction_;
    double best_opposition_ = 0;
    double latest_entry_ = -std::numeric_limits<double>::infinity();
    JPH::Vec3 incident_ = JPH::Vec3::sZero();
    JPH::Vec3 limiting_ = JPH::Vec3::sZero();
};

JPH::Vec3 face_normal(const JPH::Shape& shape, const JPH::RayCast& ray, float fraction) {
    EntryNormal entry(ray, fraction);
    switch (shape.GetSubType()) {
    case JPH::EShapeSubType::Box: {
        const auto half = static_cast<const JPH::BoxShape&>(shape).GetHalfExtent();
        for (int axis = 0; axis < 3; ++axis) {
            auto normal = JPH::Vec3::sZero();
            normal.SetComponent(axis, ray.mDirection[axis] > 0.0f ? -1.0f : 1.0f);
            entry.plane(JPH::Plane(normal, -half[axis]), 1.0e-20f);
        }
        break;
    }
    case JPH::EShapeSubType::ConvexHull: {
        const auto& hull = static_cast<const JPH::ConvexHullShape&>(shape);
        for (const auto& plane : hull.GetPlanes())
            entry.plane(plane, 1.0e-12f);
        break;
    }
    case JPH::EShapeSubType::Cylinder: {
        const auto& cylinder = static_cast<const JPH::CylinderShape&>(shape);
        const auto point = JPH::DVec3(ray.mOrigin) + JPH::DVec3(ray.mDirection) * double(fraction);
        const auto radial = JPH::Vec3(float(point.GetX()), 0, float(point.GetZ())).NormalizedOr(JPH::Vec3::sZero());
        entry.plane(JPH::Plane(radial, -cylinder.GetRadius()), 0);
        const auto cap = ray.mDirection.GetY() > 0 ? -JPH::Vec3::sAxisY() : JPH::Vec3::sAxisY();
        entry.plane(JPH::Plane(cap, -cylinder.GetHalfHeight()), 0);
        break;
    }
    default:
        break;
    }
    return entry.normal();
}

} // namespace

JPH::Vec3 ray_surface_normal(const JPH::Body& body, JPH::SubShapeID subshape, const JPH::RRayCast& ray,
                             JPH::RVec3Arg point, float fraction) {
    const auto* root = body.GetShape();
    JPH::SubShapeID remainder;
    const auto* leaf = root->GetLeafShape(subshape, remainder);
    const auto kind = leaf->GetSubType();
    if (kind != JPH::EShapeSubType::Box && kind != JPH::EShapeSubType::ConvexHull &&
        kind != JPH::EShapeSubType::Cylinder)
        return body.GetWorldSpaceSurfaceNormal(subshape, point);

    // Reproduce the solver's ray transforms before testing incident faces in leaf coordinates.
    const auto to_body = body.GetInverseCenterOfMassTransform();
    JPH::RayCast local(ray.Transformed(to_body));
    auto to_leaf = JPH::Mat44::sIdentity();
    if (root->GetSubType() == JPH::EShapeSubType::RotatedTranslated) {
        const auto& rotated = static_cast<const JPH::RotatedTranslatedShape&>(*root);
        to_leaf = JPH::Mat44::sRotation(rotated.GetRotation().Conjugated());
        local = local.Transformed(to_leaf);
    } else if (root->GetSubType() == JPH::EShapeSubType::StaticCompound) {
        const auto& compound = static_cast<const JPH::CompoundShape&>(*root);
        const auto& child = compound.GetSubShape(compound.GetSubShapeIndexFromID(subshape, remainder));
        to_leaf = JPH::Mat44::sInverseRotationTranslation(child.GetRotation(), child.GetPositionCOM());
        local = local.Transformed(to_leaf);
    }

    const auto normal = face_normal(*leaf, local, fraction);
    if (normal == JPH::Vec3::sZero())
        return body.GetWorldSpaceSurfaceNormal(subshape, point);
    return to_body.Multiply3x3Transposed(to_leaf.Multiply3x3Transposed(normal)).Normalized();
}

} // namespace khaoz::physics
