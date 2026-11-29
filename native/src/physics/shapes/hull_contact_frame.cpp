#include "physics/shapes/hull_contact_frame.hpp"

#include "physics/world/world.hpp"

#include <Jolt/Physics/Body/Body.inl>

namespace khaoz::physics {

ExactVector exact(JPH::Vec3Arg point) { return {Dyadic(point.GetX()), Dyadic(point.GetY()), Dyadic(point.GetZ())}; }

ExactVector operator+(const ExactVector& a, const ExactVector& b) { return {a.x + b.x, a.y + b.y, a.z + b.z}; }
ExactVector operator-(const ExactVector& a, const ExactVector& b) { return {a.x - b.x, a.y - b.y, a.z - b.z}; }
ExactVector operator*(const ExactVector& a, const Dyadic& b) { return {a.x * b, a.y * b, a.z * b}; }
Dyadic dot(const ExactVector& a, const ExactVector& b) { return a.x * b.x + a.y * b.y + a.z * b.z; }
ExactVector cross(const ExactVector& a, const ExactVector& b) {
    return {a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x};
}

namespace {

JPH::Vec3 divided(const ExactVector& vector, const Dyadic& divisor) {
    return {vector.x.divided_by(divisor), vector.y.divided_by(divisor), vector.z.divided_by(divisor)};
}

JPH::Vec3 unit(const ExactVector& vector) {
    auto largest = vector.x;
    for (const auto* component : {&vector.y, &vector.z})
        if ((*component * *component - largest * largest).sign() > 0)
            largest = *component;
    return divided(vector, largest.sign() < 0 ? Dyadic{} - largest : largest).Normalized();
}

} // namespace

ExactRotation::ExactRotation(JPH::QuatArg q) : axis_(exact(q.GetXYZ())), w_(q.GetW()) {
    norm = dot(axis_, axis_) + w_ * w_;
}

ExactVector ExactRotation::rotate(const ExactVector& v, const Dyadic& w) const {
    const auto twice_cross = cross(axis_, v) * Dyadic(2);
    return v * norm + twice_cross * w + cross(axis_, twice_cross);
}

ExactVector ExactRotation::forward(const ExactVector& v) const { return rotate(v, w_); }
ExactVector ExactRotation::inverse(const ExactVector& v) const { return rotate(v, Dyadic{} - w_); }

JPH::Vec3 HullContactFrame::world_point(const ExactVector& point, const Dyadic& denominator) const {
    const auto relative = point - (from + axis * Dyadic(0.5f)) * denominator;
    const auto divisor = denominator * scale * body.norm * leaf.norm;
    return divided(query_position * divisor + body.forward(leaf.forward(relative)), divisor);
}

JPH::Vec3 HullContactFrame::world_normal(const ExactVector& normal) const {
    return unit(body.forward(leaf.forward(normal)));
}

HullContactFrame hull_contact_frame(const JPH::Body& body, const PartitionedBody& installed,
                                    const PartitionedHull& hull, const khaoz_query& request) {
    const auto initial = to_quat(installed.install_pose.orientation);
    const auto live = body.GetRotation() == installed.install_rotation ? initial : body.GetRotation();
    const ExactRotation at_install(initial), at_query(live);
    const ExactRotation leaf(to_quat(hull.leaf_pose.orientation)), query(to_quat(request.pose.orientation));
    const auto position = exact(to_vec(request.pose.position));
    const auto current_offset = position - exact(body.GetCenterOfMassPosition());
    const auto install_offset = exact(installed.install_center) - exact(to_vec(installed.install_pose.position));
    // Anchor the solver's moving COM to the original installation, preserving the input origin at rest.
    const auto center =
        at_query.inverse(current_offset) * at_install.norm + at_install.inverse(install_offset) * at_query.norm;
    const auto body_scale = at_query.norm * at_install.norm;
    const auto local = leaf.inverse(center - exact(to_vec(hull.leaf_pose.position)) * body_scale) * query.norm;
    const auto scale = body_scale * leaf.norm * query.norm;
    const auto direction = leaf.inverse(at_query.inverse(query.forward(exact(JPH::Vec3::sAxisY()))));
    const auto axis = direction * (Dyadic(request.length) * at_install.norm);
    const auto motion = leaf.inverse(at_query.inverse(exact(to_vec(request.direction))));
    return {local - axis * Dyadic(0.5f), axis, motion, Dyadic(request.radius) * scale, scale, at_query, leaf, position};
}

} // namespace khaoz::physics
