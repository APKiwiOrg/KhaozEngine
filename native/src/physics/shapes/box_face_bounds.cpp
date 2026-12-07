#include "physics/shapes/box_face_bounds.hpp"

#include "physics/shapes/shape_store.hpp"

#include <Jolt/Physics/Body/Body.h>
#include <Jolt/Physics/Collision/Shape/BoxShape.h>

#include <algorithm>
#include <array>
#include <bit>

namespace khaoz::physics {
namespace {

double largest(JPH::DVec3Arg value) { return std::max({value.GetX(), value.GetY(), value.GetZ()}); }

bool inside_domain(JPH::DVec3Arg value) { return largest(value.Abs()) <= box_face_domain; }

} // namespace

std::optional<JPH::Mat44> cube_rotation(JPH::QuatArg rotation) {
    if (rotation == JPH::Quat::sIdentity())
        return JPH::Mat44::sIdentity();

    constexpr uint32_t sign_bit = 0x80000000u;
    const auto stored = rotation.GetXYZW();
    std::array<float, 4> signs{};
    uint32_t magnitude = 0;
    uint32_t count = 0;
    for (uint32_t i = 0; i < signs.size(); ++i) {
        const auto bits = std::bit_cast<uint32_t>(stored[i]);
        const auto absolute = bits & ~sign_bit;
        if (absolute == 0)
            continue;
        if (count != 0 && absolute != magnitude)
            return {};
        magnitude = absolute;
        signs[i] = (bits & sign_bit) == 0 ? 1.0f : -1.0f;
        ++count;
    }
    if (count == 0 || count == 3)
        return {};

    // The common magnitude cancels. Products of the signs divided by the squared norm are dyadic.
    const auto [x, y, z, w] = signs;
    const float k = 2.0f / static_cast<float>(count);
    return JPH::Mat44(JPH::Vec4(1 - k * (y * y + z * z), k * (x * y + z * w), k * (x * z - y * w), 0),
                      JPH::Vec4(k * (x * y - z * w), 1 - k * (x * x + z * z), k * (y * z + x * w), 0),
                      JPH::Vec4(k * (x * z + y * w), k * (y * z - x * w), 1 - k * (x * x + y * y), 0),
                      JPH::Vec4(0, 0, 0, 1));
}

void BoxFaceBounds::include(const RepresentedLeaf& leaf) {
    if (leaf.solver->GetSubType() != JPH::EShapeSubType::Box)
        return;
    const auto rotation = cube_rotation(leaf.rotation);
    if (!rotation)
        return;
    const auto half =
        JPH::DVec3(rotation->Multiply3x3(static_cast<const JPH::BoxShape&>(*leaf.solver).GetHalfExtent()).Abs());
    const auto center = JPH::DVec3(leaf.position_com);
    min_ = JPH::DVec3::sMin(min_, rounded_outward(center - half, -DBL_MAX));
    max_ = JPH::DVec3::sMax(max_, rounded_outward(center + half, DBL_MAX));
}

std::optional<BoxFaceFrame> BoxFaceBounds::frame(const JPH::Body& body) const {
    if (min_.GetX() > max_.GetX())
        return {};
    const auto axes = cube_rotation(body.GetRotation());
    const auto center = JPH::DVec3(body.GetCenterOfMassPosition());
    if (!axes || !inside_domain(center) || !inside_domain(min_) || !inside_domain(max_))
        return {};

    // A signed permutation maps these opposite corners to extrema on every world axis.
    const JPH::DMat44 permutation(*axes);
    const auto a = permutation.Multiply3x3(min_);
    const auto b = permutation.Multiply3x3(max_);
    const auto lower = rounded_outward(center + JPH::DVec3::sMin(a, b), -DBL_MAX);
    const auto upper = rounded_outward(center + JPH::DVec3::sMax(a, b), DBL_MAX);
    // Discovery reaches a body through the bound Jolt cached for it, so that bound must lie within the pad.
    const auto& cached = body.GetWorldSpaceBounds();
    const auto shortfall =
        rounded_outward(JPH::DVec3::sMax(JPH::DVec3(cached.mMin) - lower, upper - JPH::DVec3(cached.mMax)), DBL_MAX);
    if (largest(shortfall) > box_face_discovery_pad)
        return {};
    return BoxFaceFrame{*axes, center};
}

} // namespace khaoz::physics
