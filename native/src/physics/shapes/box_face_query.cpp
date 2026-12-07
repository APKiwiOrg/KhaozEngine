#include "physics/shapes/box_face_query.hpp"

#include "physics/shapes/shape_store.hpp"

#include <Jolt/Physics/Collision/Shape/BoxShape.h>

#include <algorithm>
#include <array>
#include <cfloat>
#include <cmath>
#include <initializer_list>

namespace khaoz::physics {
namespace {

// A binary64 value with an upper bound on its distance from the real number it stands for.
struct Rounded {
    double value = 0;
    double error = 0;
};

constexpr double half_ulp = 0x1p-53;

// Outweighs the rounding of the few additions that accumulate a bound.
double widened(double error) { return error * (1 + 0x1p-50); }

Rounded sum(Rounded a, Rounded b) {
    const double value = a.value + b.value;
    const double part = value - a.value;
    // Knuth's two-sum yields the rounding of the addition exactly, so exact inputs keep a zero bound.
    const double residue = (a.value - (value - part)) + (b.value - part);
    return {value, widened(a.error + b.error + std::abs(residue))};
}

Rounded difference(Rounded a, Rounded b) { return sum(a, {-b.value, b.error}); }

Rounded magnitude(Rounded a) { return {std::abs(a.value), a.error}; }

// A zero fused residual marks an exact product or quotient, which adds no rounding of its own.
Rounded scaled(double exact_factor, Rounded a) {
    const double value = exact_factor * a.value;
    const double own = std::fma(exact_factor, a.value, -value) == 0 ? 0 : std::abs(value) * half_ulp;
    return {value, widened(std::abs(exact_factor) * a.error + own)};
}

Rounded divided(Rounded a, double exact_divisor) {
    const double value = a.value / exact_divisor;
    const double own = std::fma(value, exact_divisor, -a.value) == 0 ? 0 : std::abs(value) * half_ulp;
    return {value, widened(a.error / exact_divisor + own)};
}

std::optional<int> certain_sign(Rounded a) {
    if (a.value > a.error)
        return 1;
    if (a.value < -a.error)
        return -1;
    if (a.error == 0)
        return 0;
    return {};
}

std::optional<uint32_t> nearest_inside_axis(const std::array<Rounded, 3>& offsets) {
    uint32_t nearest = 0;
    for (uint32_t axis = 1; axis < 3; ++axis) {
        if (offsets[axis].value > offsets[nearest].value)
            nearest = axis;
    }
    if (certain_sign(offsets[nearest]) != -1)
        return {};
    for (const uint32_t other : {(nearest + 1) % 3, (nearest + 2) % 3}) {
        if (certain_sign(difference(offsets[nearest], offsets[other])) != 1)
            return {};
    }
    return nearest;
}

} // namespace

std::optional<BoxFaceProbe> BoxFaceProbe::make(const khaoz_query& request, float half_height) {
    if (request.kind == KHAOZ_QUERY_RAY ||
        (request.length != 0 && (request.pose.orientation.x != 0 || request.pose.orientation.z != 0)))
        return {};

    BoxFaceProbe probe;
    probe.penetration_ = request.kind == KHAOZ_QUERY_CAPSULE_PENETRATION;
    probe.start_ = {request.pose.position.x, request.pose.position.y, request.pose.position.z};
    if (!probe.penetration_) {
        probe.direction_ = {request.direction.x, request.direction.y, request.direction.z};
        probe.range_ = request.max_distance;
    }
    probe.radius_ = request.radius;
    probe.half_height_ = half_height;
    for (uint32_t axis = 0; axis < 3; ++axis) {
        // The product of two binary32 values is exact in binary64. Every sum rounds away from the capsule.
        const double end = probe.start_[axis] + probe.direction_[axis] * probe.range_;
        const double reach = std::nextafter(probe.radius_ + (axis == 1 ? probe.half_height_ : 0), DBL_MAX);
        const double lower =
            std::nextafter(std::min(probe.start_[axis], std::nextafter(end, -DBL_MAX)) - reach, -DBL_MAX);
        const double upper =
            std::nextafter(std::max(probe.start_[axis], std::nextafter(end, DBL_MAX)) + reach, DBL_MAX);
        if (!(lower >= -box_face_domain && upper <= box_face_domain))
            return {};
        probe.lower_.SetComponent(axis, lower);
        probe.upper_.SetComponent(axis, upper);
    }
    return probe;
}

JPH::AABox BoxFaceProbe::search_bounds() const {
    const auto pad = JPH::DVec3::sReplicate(box_face_discovery_pad);
    return {rounded_outward(lower_ - pad, -DBL_MAX).ToVec3RoundDown(),
            rounded_outward(upper_ + pad, DBL_MAX).ToVec3RoundUp()};
}

BoxFaceHit BoxFaceProbe::classify(const BoxFaceFrame& frame, const RepresentedLeaf& leaf) const {
    if (leaf.solver->GetSubType() != JPH::EShapeSubType::Box)
        return {};
    // Multiplying the stored quaternions before qualifying them can erase a real tilt.
    const auto leaf_rotation = cube_rotation(leaf.rotation);
    if (!leaf_rotation)
        return {};
    const auto rotation = frame.rotation.Multiply3x3(*leaf_rotation);
    const auto local_half = static_cast<const JPH::BoxShape&>(*leaf.solver).GetHalfExtent();
    const auto half =
        JPH::DVec3(rotation.GetAxisX().Abs() * local_half.GetX() + rotation.GetAxisY().Abs() * local_half.GetY() +
                   rotation.GetAxisZ().Abs() * local_half.GetZ());
    const auto leaf_offset = JPH::DVec3(frame.rotation.Multiply3x3(leaf.position_com));

    // An upright capsule is a sphere against a box extended by the axis half-length.
    std::array<Rounded, 3> start;
    std::array<Rounded, 3> expanded;
    std::array<Rounded, 3> offsets;
    for (uint32_t axis = 0; axis < 3; ++axis) {
        start[axis] = difference(difference({start_[axis]}, {frame.center[axis]}), {leaf_offset[axis]});
        expanded[axis] = axis == 1 ? sum({half[axis]}, {half_height_}) : Rounded{half[axis]};
        offsets[axis] = difference(magnitude(start[axis]), expanded[axis]);
    }

    const auto hit_at_face = [&](uint32_t axis, double side, JPH::DVec3Arg position, double distance) {
        auto point = JPH::DVec3::sClamp(position, -half, half);
        point.SetComponent(axis, side * half[axis]);
        auto normal = JPH::Vec3::sZero();
        normal.SetComponent(axis, static_cast<float>(side));
        return BoxFaceHit{BoxFaceStatus::hit, static_cast<float>(distance),
                          JPH::Vec3(frame.center + (leaf_offset + point)), normal};
    };

    // A supporting plane gives first contact only when the projected point is in the face interior.
    // A decision inside its rounding bound leaves the leaf unclassified.
    for (uint32_t axis = 0; axis < 3; ++axis) {
        const auto offset = offsets[axis];
        const auto outside = certain_sign(offset);
        if (!outside)
            return {};
        if (*outside < 0)
            continue;
        const auto side = certain_sign(start[axis]);
        if (!side || *side == 0)
            return {};

        const double sign = *side;
        const auto gap = difference(offset, {radius_});
        const double closing = -sign * direction_[axis];
        const auto beyond = certain_sign(difference(gap, {closing > 0 ? closing * range_ : 0}));
        const auto apart = certain_sign(gap);
        if (!beyond)
            return {};
        if (*beyond > 0)
            return {BoxFaceStatus::clear};
        if (!apart)
            return {};

        const auto travel = *apart > 0 ? divided(gap, closing) : Rounded{};
        auto position = JPH::DVec3::sZero();
        bool interior = true;
        for (const uint32_t other : {(axis + 1) % 3, (axis + 2) % 3}) {
            const auto moved = *apart > 0 ? sum(start[other], scaled(direction_[other], travel)) : start[other];
            const auto inside = certain_sign(difference(expanded[other], magnitude(moved)));
            if (!inside)
                return {};
            interior = interior && *inside > 0;
            position.SetComponent(other, moved.value);
        }
        if (!interior)
            continue;
        if (*apart == 0 && (penetration_ || (range_ > 0 && closing <= 0)))
            return {BoxFaceStatus::clear};

        const double distance = penetration_ ? -gap.value : travel.value;
        return hit_at_face(axis, sign, position, distance);
    }

    if (!penetration_)
        return {};
    // Inside the expanded box, the radius adds equally to the exit distance through every face.
    const auto axis = nearest_inside_axis(offsets);
    if (!axis)
        return {};
    const auto side = certain_sign(start[*axis]);
    if (!side || *side == 0)
        return {};
    const JPH::DVec3 position(start[0].value, start[1].value, start[2].value);
    return hit_at_face(*axis, *side, position, -difference(offsets[*axis], {radius_}).value);
}

} // namespace khaoz::physics
