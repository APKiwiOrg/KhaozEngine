#pragma once

#include "pose_math.hpp"
#include "slerp_trig.hpp"

#include <array>

namespace khaoz::render::animation::kernels {

using namespace lanes;

struct pose_lanes {
    four translation;
    four rotation;
    four scale;
};

static KHAOZ_ANIMATION_INLINE pose_lanes load_pose(const pose& value) noexcept {
    return {load3(value.translation.data()), load(value.rotation.data()), load3(value.scale.data())};
}

static KHAOZ_ANIMATION_INLINE void store_pose(pose& to, const pose_lanes& value) noexcept {
    store3(to.translation.data(), value.translation);
    store(to.rotation.data(), value.rotation);
    store3(to.scale.data(), value.scale);
}

static KHAOZ_ANIMATION_INLINE four normalize(four value) noexcept {
    return div(value, sqrt_broadcast(dot(value, value)));
}

static KHAOZ_ANIMATION_INLINE four multiply(four a, four b) noexcept {
    four result = mul(b, broadcast<3>(a));
    result = add(mul(mul(reversed(b), broadcast<0>(a)), set(1.0F, -1.0F, 1.0F, -1.0F)), result);
    result = add(mul(mul(halves_swapped(b), broadcast<1>(a)), set(1.0F, 1.0F, -1.0F, -1.0F)), result);
    return add(mul(mul(pairs_swapped(b), broadcast<2>(a)), set(-1.0F, 1.0F, 1.0F, -1.0F)), result);
}

static KHAOZ_ANIMATION_INLINE four inverse(four value) noexcept {
    const float length_squared = dot(value, value);
    if (length_squared <= 1.192092896e-7F)
        return splat(0.0F);
    return div(mul(value, set(-1.0F, -1.0F, -1.0F, 1.0F)), splat(length_squared));
}

template <form Form>
static KHAOZ_ANIMATION_INLINE four slerp(four from, four to, float amount, slerp_trig::sine_kernel sine) noexcept {
    float cos_omega = dot(from, to);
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
    } else if constexpr (Form == form::fused_fast) {
        const float omega = slerp_trig::arc_cosine(cos_omega).value;
        const four arguments = set(omega, (1.0F - amount) * omega, amount * omega, 0.0F);
#if defined(_MSC_VER) && !defined(__clang__)
        // MSVC does not inline through a function pointer, and GCC refuses the direct call from a baseline template.
        static_cast<void>(sine);
        const four sines = slerp_trig::sine(arguments).value;
#else
        const four sines = sine(arguments).value;
#endif
        const float inverse_sin = 1.0F / get<0>(sines);
        first = get<1>(sines) * inverse_sin;
        second = get<2>(sines) * inverse_sin * sign;
    } else {
        const float omega = cr_acosf(cos_omega);
        const float inverse_sin = 1.0F / cr_sinf(omega);
        first = cr_sinf((1.0F - amount) * omega) * inverse_sin;
        second = cr_sinf(amount * omega) * inverse_sin * sign;
    }

    return add(mul(from, splat(first)), mul(to, splat(second)));
}

template <form Form>
static KHAOZ_ANIMATION_INLINE pose_lanes blend(const pose_lanes& from, const pose_lanes& to, float amount,
                                               slerp_trig::sine_kernel sine) noexcept {
    return {lanes::lerp<Form>(from.translation, to.translation, amount),
            normalize(slerp<Form>(from.rotation, to.rotation, amount, sine)),
            lanes::lerp<Form>(from.scale, to.scale, amount)};
}

template <form Form>
static KHAOZ_ANIMATION_INLINE pose_lanes additive(const pose_lanes& base, const pose_lanes& sample,
                                                  const pose_lanes& reference, float weight,
                                                  slerp_trig::sine_kernel sine) noexcept {
    const four translation = sub(sample.translation, reference.translation);
    const four scale = sub(sample.scale, reference.scale);
    const four full = normalize(multiply(inverse(reference.rotation), sample.rotation));
    const four partial =
        weight >= 1.0F ? full : normalize(slerp<Form>(set(0.0F, 0.0F, 0.0F, 1.0F), full, weight, sine));
    return {add(base.translation, mul(translation, splat(weight))), normalize(multiply(base.rotation, partial)),
            add(base.scale, mul(scale, splat(weight)))};
}

// CreateFromQuaternion without the identity column and row.
static KHAOZ_ANIMATION_INLINE std::array<float, 9> rotation_rows(four rotation) noexcept {
    const float x = get<0>(rotation);
    const float y = get<1>(rotation);
    const float z = get<2>(rotation);
    const float w = get<3>(rotation);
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

static KHAOZ_ANIMATION_INLINE matrix_rows local_matrix(const pose& local, bool fused) noexcept {
    const auto [xx, xy, xz, yx, yy, yz, zx, zy, zz] = rotation_rows(load(local.rotation.data()));
    const four x = mul(set(xx, xy, xz, 0.0F), splat(local.scale[0]));
    const four y = mul(set(yx, yy, yz, 0.0F), splat(local.scale[1]));
    const four z = mul(set(zx, zy, zz, 0.0F), splat(local.scale[2]));
    const four w = set(local.translation[0], local.translation[1], local.translation[2], 1.0F);
    // Only the full products propagate nonfinite values through their zero terms.
    if (!all_finite(x, y, z, w))
        return load_matrix(to_matrix_by_products(local, fused).data());
    // The full products turn -0 into +0, but MSVC folds away addition of +0.
    return {clear_zero_sign(x), clear_zero_sign(y), clear_zero_sign(z), clear_zero_sign(w)};
}

} // namespace khaoz::render::animation::kernels
