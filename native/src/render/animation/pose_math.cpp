#include "pose_math.hpp"

#include <cmath>

extern "C" {
float cr_acosf(float value);
float cr_sinf(float value);
}

namespace khaoz::render::animation {
namespace {

// Vector128.Dot adds the low pair and the high pair.
float dot4(const quaternion& a, const quaternion& b) noexcept {
    return lanes::dot(lanes::load(a.data()), lanes::load(b.data()));
}

quaternion stored(lanes::four value) noexcept {
    quaternion result{};
    lanes::store(result.data(), value);
    return result;
}

// b * a.w, then three shuffled rows of b, each scaled by a lane of a, given its signs and added in turn.
constexpr quaternion signs_x{1.0F, -1.0F, 1.0F, -1.0F};
constexpr quaternion signs_y{1.0F, 1.0F, -1.0F, -1.0F};
constexpr quaternion signs_z{-1.0F, 1.0F, 1.0F, -1.0F};

template <bool Fused> frame_vec3 lerped(const frame_vec3& from, const frame_vec3& to, float amount) noexcept {
    const lanes::four scaled = lanes::mul(lanes::load3(to.data()), lanes::splat(amount));
    frame_vec3 result{};
    lanes::store3(result.data(),
                  lanes::multiply_add<Fused>(lanes::load3(from.data()), lanes::splat(1.0F - amount), scaled));
    return result;
}

} // namespace

quaternion normalize(quaternion value) noexcept {
    const lanes::four lanes_of_value = lanes::load(value.data());
    const float length = std::sqrt(lanes::dot(lanes_of_value, lanes_of_value));
    return stored(lanes::div(lanes_of_value, lanes::splat(length)));
}

quaternion multiply(quaternion a, quaternion b) noexcept {
    using namespace lanes;
    const four rows = load(b.data());
    four result = mul(rows, splat(a[3]));
    result = lanes::add(mul(mul(reversed(rows), splat(a[0])), load(signs_x.data())), result);
    result = lanes::add(mul(mul(halves_swapped(rows), splat(a[1])), load(signs_y.data())), result);
    result = lanes::add(mul(mul(pairs_swapped(rows), splat(a[2])), load(signs_z.data())), result);
    return stored(result);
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

    return stored(lanes::add(lanes::mul(lanes::load(from.data()), lanes::splat(first)),
                             lanes::mul(lanes::load(to.data()), lanes::splat(second))));
}

frame_vec3 lerp(frame_vec3 from, frame_vec3 to, float amount, bool fused) noexcept {
    return fused ? lerped<true>(from, to, amount) : lerped<false>(from, to, amount);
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

namespace {

// The rows of CreateFromQuaternion, without the column and row that are those of the identity.
std::array<float, 9> rotation_rows(quaternion rotation) noexcept {
    const auto [x, y, z, w] = rotation;
    const float xx = x * x;
    const float yy = y * y;
    const float zz = z * z;
    const float xy = x * y;
    const float wz = z * w;
    const float xz = z * x;
    const float wy = y * w;
    const float yz = y * z;
    const float wx = x * w;
    return {1.0F - 2.0F * (yy + zz), 2.0F * (xy + wz),        2.0F * (xz - wy),
            2.0F * (xy - wz),        1.0F - 2.0F * (zz + xx), 2.0F * (yz + wx),
            2.0F * (xz + wy),        2.0F * (yz - wx),        1.0F - 2.0F * (yy + xx)};
}

} // namespace

matrix to_matrix_by_products(const pose& local, bool fused) noexcept {
    const std::array<float, 9> rows = rotation_rows(local.rotation);
    const matrix scale{local.scale[0], 0.0F, 0.0F,           0.0F, 0.0F, local.scale[1], 0.0F, 0.0F,
                       0.0F,           0.0F, local.scale[2], 0.0F, 0.0F, 0.0F,           0.0F, 1.0F};
    const matrix rotation{rows[0], rows[1], rows[2], 0.0F, rows[3], rows[4], rows[5], 0.0F,
                          rows[6], rows[7], rows[8], 0.0F, 0.0F,    0.0F,    0.0F,    1.0F};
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

matrix to_matrix(const pose& local, bool fused) noexcept {
    std::array<float, 9> rows = rotation_rows(local.rotation);
    bool finite = true;
    for (std::size_t element = 0; element < rows.size(); ++element) {
        rows[element] *= local.scale[element / 3];
        finite = finite && std::isfinite(rows[element]);
    }
    // An infinity or a NaN reaches elements through the products with zero, which only the full products carry.
    for (const float lane : local.translation)
        finite = finite && std::isfinite(lane);
    if (!finite)
        return to_matrix_by_products(local, fused);
    // The last term of each sum is a zero or the value itself, so adding +0 gives its bits: -0 becomes +0.
    return {rows[0] + 0.0F,
            rows[1] + 0.0F,
            rows[2] + 0.0F,
            0.0F,
            rows[3] + 0.0F,
            rows[4] + 0.0F,
            rows[5] + 0.0F,
            0.0F,
            rows[6] + 0.0F,
            rows[7] + 0.0F,
            rows[8] + 0.0F,
            0.0F,
            local.translation[0] + 0.0F,
            local.translation[1] + 0.0F,
            local.translation[2] + 0.0F,
            1.0F};
}

} // namespace khaoz::render::animation
