#include "pose_math.hpp"

#include <cmath>

extern "C" {
float cr_acosf(float value);
float cr_sinf(float value);
}

namespace khaoz::render::animation {
namespace {

// Vector128.Dot adds the low pair and the high pair.
float dot4(quaternion a, quaternion b) noexcept { return (a[0] * b[0] + a[1] * b[1]) + (a[2] * b[2] + a[3] * b[3]); }

} // namespace

quaternion normalize(quaternion value) noexcept {
    const float length = std::sqrt(dot4(value, value));
    return {value[0] / length, value[1] / length, value[2] / length, value[3] / length};
}

quaternion multiply(quaternion a, quaternion b) noexcept {
    quaternion result{b[0] * a[3], b[1] * a[3], b[2] * a[3], b[3] * a[3]};
    const auto add_row = [&result](quaternion row, float factor, quaternion sign) noexcept {
        for (std::size_t lane = 0; lane < result.size(); ++lane)
            result[lane] = (row[lane] * factor) * sign[lane] + result[lane];
    };
    add_row({b[3], b[2], b[1], b[0]}, a[0], {1.0F, -1.0F, 1.0F, -1.0F});
    add_row({b[2], b[3], b[0], b[1]}, a[1], {1.0F, 1.0F, -1.0F, -1.0F});
    add_row({b[1], b[0], b[3], b[2]}, a[2], {-1.0F, 1.0F, 1.0F, -1.0F});
    return result;
}

quaternion inverse(quaternion value) noexcept {
    const float length_squared = dot4(value, value);
    if (length_squared <= 1.192092896e-7F)
        return {};
    return {value[0] * -1.0F / length_squared, value[1] * -1.0F / length_squared, value[2] * -1.0F / length_squared,
            value[3] / length_squared};
}

quaternion slerp(quaternion from, quaternion to, float amount) noexcept {
    float cos_omega = dot4(from, to);
    float sign = 1.0F;
    if (cos_omega < 0.0F) {
        cos_omega = -cos_omega;
        sign = -1.0F;
    }

    float first{};
    float second{};
    if (cos_omega > 1.0F - 1e-6F) {
        first = 1.0F - amount;
        second = amount * sign;
    } else {
        const float omega = cr_acosf(cos_omega);
        const float inverse_sin = 1.0F / cr_sinf(omega);
        first = cr_sinf((1.0F - amount) * omega) * inverse_sin;
        second = cr_sinf(amount * omega) * inverse_sin * sign;
    }

    quaternion result{};
    for (std::size_t lane = 0; lane < result.size(); ++lane)
        result[lane] = from[lane] * first + to[lane] * second;
    return result;
}

frame_vec3 lerp(frame_vec3 from, frame_vec3 to, float amount, bool fused) noexcept {
    const float keep = 1.0F - amount;
    frame_vec3 result{};
    for (std::size_t lane = 0; lane < result.size(); ++lane)
        result[lane] = frame_multiply_add(from[lane], keep, to[lane] * amount, fused);
    return result;
}

pose blend(const pose& from, const pose& to, float amount, bool fused) noexcept {
    return {lerp(from.translation, to.translation, amount, fused), normalize(slerp(from.rotation, to.rotation, amount)),
            lerp(from.scale, to.scale, amount, fused)};
}

pose add(const pose& base, const pose& sample, const pose& reference, float weight) noexcept {
    const frame_vec3 translation = sample.translation - reference.translation;
    const frame_vec3 scale = sample.scale - reference.scale;
    const quaternion full = normalize(multiply(inverse(reference.rotation), sample.rotation));
    const quaternion partial = weight >= 1.0F ? full : normalize(slerp({0.0F, 0.0F, 0.0F, 1.0F}, full, weight));
    return {base.translation + translation * weight, normalize(multiply(base.rotation, partial)),
            base.scale + scale * weight};
}

matrix to_matrix(const pose& local, bool fused) noexcept {
    const auto [x, y, z, w] = local.rotation;
    const float xx = x * x;
    const float yy = y * y;
    const float zz = z * z;
    const float xy = x * y;
    const float wz = z * w;
    const float xz = z * x;
    const float wy = y * w;
    const float yz = y * z;
    const float wx = x * w;

    const matrix scale{local.scale[0], 0.0F, 0.0F,           0.0F, 0.0F, local.scale[1], 0.0F, 0.0F,
                       0.0F,           0.0F, local.scale[2], 0.0F, 0.0F, 0.0F,           0.0F, 1.0F};
    const matrix rotation{1.0F - 2.0F * (yy + zz),
                          2.0F * (xy + wz),
                          2.0F * (xz - wy),
                          0.0F,
                          2.0F * (xy - wz),
                          1.0F - 2.0F * (zz + xx),
                          2.0F * (yz + wx),
                          0.0F,
                          2.0F * (xz + wy),
                          2.0F * (yz - wx),
                          1.0F - 2.0F * (yy + xx),
                          0.0F,
                          0.0F,
                          0.0F,
                          0.0F,
                          1.0F};
    const matrix translation{1.0F,
                             0.0F,
                             0.0F,
                             0.0F,
                             0.0F,
                             1.0F,
                             0.0F,
                             0.0F,
                             0.0F,
                             0.0F,
                             1.0F,
                             0.0F,
                             local.translation[0],
                             local.translation[1],
                             local.translation[2],
                             1.0F};
    return frame_multiply(frame_multiply(scale, rotation, fused), translation, fused);
}

} // namespace khaoz::render::animation
