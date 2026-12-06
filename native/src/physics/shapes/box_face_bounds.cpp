#include "physics/shapes/box_face_bounds.hpp"

#include "physics/shapes/shape_store.hpp"
#include "physics/world/world.hpp"

#include <Jolt/Physics/Collision/Shape/BoxShape.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>

namespace khaoz::physics {
namespace {

JPH::DVec3 outward(JPH::DVec3 value, double toward) {
    for (uint32_t axis = 0; axis < 3; ++axis)
        value.SetComponent(axis, std::nextafter(value[axis], toward));
    return value;
}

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
    return JPH::Mat44({1 - k * (y * y + z * z), k * (x * y + z * w), k * (x * z - y * w), 0},
                      {k * (x * y - z * w), 1 - k * (x * x + z * z), k * (y * z + x * w), 0},
                      {k * (x * z + y * w), k * (y * z - x * w), 1 - k * (x * x + y * y), 0}, {0, 0, 0, 1});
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
    min_ = JPH::DVec3::sMin(min_, outward(center - half, -DBL_MAX));
    max_ = JPH::DVec3::sMax(max_, outward(center + half, DBL_MAX));
}

double BoxFaceBounds::padding(JPH::Vec3Arg center, JPH::QuatArg rotation, const JPH::AABox& cached) const {
    if (min_.GetX() > max_.GetX())
        return 0;
    const auto axes = cube_rotation(rotation);
    if (!axes)
        return 0;
    // A signed permutation maps these opposite corners to extrema on every world axis.
    const JPH::DMat44 permutation(*axes);
    const auto a = permutation.Multiply3x3(min_);
    const auto b = permutation.Multiply3x3(max_);
    const auto lower = outward(JPH::DVec3(center) + JPH::DVec3::sMin(a, b), -DBL_MAX);
    const auto upper = outward(JPH::DVec3(center) + JPH::DVec3::sMax(a, b), DBL_MAX);
    const auto deficit = JPH::DVec3::sMax(JPH::DVec3(cached.mMin) - lower, upper - JPH::DVec3(cached.mMax));
    const double gap = std::max({deficit.GetX(), deficit.GetY(), deficit.GetZ()});
    return gap > 0 ? std::nextafter(gap, DBL_MAX) : 0;
}

void World::include_box_query_bounds(const RepresentedGeometry& geometry, const JPH::Body& body) {
    box_query_padding_ =
        std::max(box_query_padding_, geometry.box_faces.padding(body.GetCenterOfMassPosition(), body.GetRotation(),
                                                                body.GetWorldSpaceBounds()));
}

void World::refresh_box_query_bounds() {
    box_query_padding_ = 0;
    bodies_.for_each([&](const BodyEntry& entry) {
        const auto& body = *physics_.GetBodyLockInterfaceNoLock().TryGetBody(entry.id);
        include_box_query_bounds(*entry.shape.geometry, body);
    });
}

} // namespace khaoz::physics
