#include "physics/shapes/shape_store.hpp"

#include "physics/world/world.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

namespace khaoz::physics {
namespace {

struct ExactSum {
    double head;
    double tail;
};

ExactSum sum(float a, float b) {
    // A binary64 sum can lose the smaller binary32 addend when their exponents are far apart.
    const double head = double(a) + b;
    const double offset = head - a;
    return {head, (double(a) - (head - offset)) + (double(b) - offset)};
}

double squared_frame_shift(JPH::Vec3Arg point, khaoz_vec3 origin, JPH::Vec3Arg initial_point,
                           khaoz_vec3 initial_origin) {
    const auto frame = to_vec(origin), initial_frame = to_vec(initial_origin);
    const auto shift = [&](uint32_t axis) {
        if (frame[axis] == initial_frame[axis])
            return std::abs(double(point[axis]) - initial_point[axis]);
        const auto current = sum(point[axis], frame[axis]);
        const auto initial = sum(initial_point[axis], initial_frame[axis]);
        return std::abs(current.head - initial.head) + std::abs(current.tail - initial.tail);
    };
    const double x = shift(0), y = shift(1), z = shift(2);
    return x * x + y * y + z * z;
}

} // namespace

float static_authored_drift(const PlacedGeometry& placed, uint32_t id, JPH::Vec3Arg center, khaoz_vec3 origin) {
    if (!placed.installation)
        return 0;
    const auto& installation = *placed.installation;
    const float installed_drift = installation.errors[id];
    if (!std::isfinite(installed_drift))
        return installed_drift;
    const auto initial_center = to_vec(installation.center);
    if (placed.center == initial_center && to_vec(origin) == to_vec(installation.origin))
        return installed_drift;

    const auto offset = placed.geometry->leaves[id].position_com;
    const bool shifted_leaf = offset != JPH::Vec3::sZero();
    const auto initial_leaf_center = shifted_leaf ? initial_center + placed.rotation * offset : initial_center;
    auto squared = squared_frame_shift(center, origin, initial_leaf_center, installation.origin);
    if (shifted_leaf && placed.rotation != JPH::Quat::sIdentity()) {
        const auto collision_offset = JPH::Mat44::sRotation(placed.rotation).Multiply3x3(offset);
        squared = std::max(squared, squared_frame_shift(placed.center + collision_offset, origin,
                                                        initial_center + collision_offset, installation.origin));
    }
    if (squared == 0)
        return installed_drift;

    // Rebasing keeps the affine bases. The pad covers binary64 rounding of the translation norm and its sum.
    const double bound =
        (double(installed_drift) + std::sqrt(squared)) * (1 + 16 * std::numeric_limits<double>::epsilon());
    if (!(bound <= std::numeric_limits<float>::max()))
        return std::numeric_limits<float>::infinity();
    const float rounded = float(bound);
    return double(rounded) < bound ? std::nextafter(rounded, std::numeric_limits<float>::infinity()) : rounded;
}

} // namespace khaoz::physics
