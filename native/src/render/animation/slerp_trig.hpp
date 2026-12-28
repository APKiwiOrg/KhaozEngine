#pragma once

#include "lanes.hpp"

#include <bit>
#include <cstdint>

extern "C" {
float cr_acosf(float value);
float cr_sinf(float value);
}

namespace khaoz::render::animation::slerp_trig {

inline constexpr std::uint32_t sine_last = 0x3fc90fdbU;
inline constexpr std::uint32_t arc_cosine_last = 0x3f800000U;
inline constexpr double rounding_margin = 0x1p-42;

struct sine_result {
    lanes::four value;
    unsigned fallback_mask;
};

using sine_kernel = sine_result (*)(lanes::four) noexcept;

struct arc_cosine_result {
    float value;
    bool used_fallback;
};

// Chebyshev truncation of sin(x)/x in x*x on [0, 5/2]. The relative guard also covers binary64 evaluation.
KHAOZ_ANIMATION_FMA_TARGET static KHAOZ_ANIMATION_INLINE lanes::sine_block evaluate_sine(lanes::sine_block x) noexcept {
    using namespace lanes;
    const auto z = mul(x, x);
    const auto z2 = mul(z, z);
    const auto z4 = mul(z2, z2);
    const auto p0 = fused_add(z, splat_double(-0x1.5555555542572p-3), splat_double(0x1.ffffffffffe10p-1));
    const auto p2 = fused_add(z, splat_double(-0x1.a019fd0e864b9p-13), splat_double(0x1.1111110976580p-7));
    const auto p4 = fused_add(z, splat_double(-0x1.ae01cc0fb93abp-26), splat_double(0x1.71dceb819b348p-19));
    const auto p46 = fused_add(z2, splat_double(0x1.52b6ce6a06eeap-33), p4);
    return mul(x, fused_add(z4, p46, fused_add(z2, p2, p0)));
}

#if defined(_MSC_VER)
__declspec(noinline)
#else
[[gnu::noinline, gnu::cold]]
#endif
static inline lanes::four sine_fallback(lanes::four input, lanes::four estimate, unsigned mask) noexcept {
    float arguments[4];
    float rounded[4];
    lanes::store(arguments, input);
    lanes::store(rounded, estimate);
    while (mask != 0) {
        const int lane = std::countr_zero(mask);
        rounded[lane] = cr_sinf(arguments[lane]);
        mask &= mask - 1;
    }
    return lanes::load(rounded);
}

KHAOZ_ANIMATION_FMA_TARGET static KHAOZ_ANIMATION_INLINE sine_result sine(lanes::four input) noexcept {
    using namespace lanes;
    const four in_range = bits_at_most(input, sine_last);
    const four safe = and_bits(input, in_range);
    const auto below = splat_double(1.0 - rounding_margin);
    const auto above = splat_double(1.0 + rounding_margin);
#if defined(KHAOZ_ANIMATION_AVX_SINE)
    const auto estimate = evaluate_sine(widen_sine(safe));
    const auto lower = narrow(mul(estimate, below));
    const auto upper = narrow(mul(estimate, above));
#else
    const auto low = evaluate_sine(widen_low(safe));
    const auto high = evaluate_sine(widen_high(safe));
    const auto lower = narrow(mul(low, below), mul(high, below));
    const auto upper = narrow(mul(low, above), mul(high, above));
#endif
    const unsigned uncertain = 15U ^ mask_bits(and_bits(in_range, equal_bits(lower, upper)));
    if (uncertain != 0) [[unlikely]]
        return {sine_fallback(input, lower, uncertain), uncertain};
    return {lower, 0};
}

// Chebyshev truncation of (asin(x) - x)/x^3 in x*x on [0, 1/4].
static KHAOZ_ANIMATION_INLINE double arc_sine_small(double x) noexcept {
    using lanes::fused_add;
    const double z = x * x;
    const double z2 = z * z;
    const double z4 = z2 * z2;
    const double p0 = fused_add(z, 0x1.33333335ccb2ep-4, 0x1.5555555554e98p-3);
    const double p2 = fused_add(z, 0x1.f1c825db73196p-6, 0x1.6db6d8c9b2266p-5);
    const double p4 = fused_add(z, 0x1.1dcbe11b5dcc2p-6, 0x1.6e714f7cd8cccp-6);
    const double p6 = fused_add(z, 0x1.01c709f8fd3e3p-6, 0x1.afaa326db3eb5p-7);
    const double p8 = fused_add(z, 0x1.cb0a005260b0bp-6, -0x1.918f2509a60f2p-9);
    const double p48 = fused_add(z4, p8, fused_add(z2, p6, p4));
    const double p = fused_add(z4, p48, fused_add(z2, p2, p0));
    return fused_add(x * z, p, x);
}

static KHAOZ_ANIMATION_INLINE arc_cosine_result arc_cosine(float input) noexcept {
    if (std::bit_cast<std::uint32_t>(input) > arc_cosine_last) [[unlikely]]
        return {cr_acosf(input), true};
    const double x = input;
    // The half-angle identity avoids cancellation near 1 and keeps the asin argument at most 1/2.
    const double estimate =
        x <= 0.5 ? 0x1.921fb54442d18p+0 - arc_sine_small(x) : 2.0 * arc_sine_small(lanes::sqrt_double(0.5 * (1.0 - x)));
    const float lower = static_cast<float>(estimate * (1.0 - rounding_margin));
    const float upper = static_cast<float>(estimate * (1.0 + rounding_margin));
    if (lower != upper) [[unlikely]]
        return {cr_acosf(input), true};
    return {lower, false};
}

} // namespace khaoz::render::animation::slerp_trig
