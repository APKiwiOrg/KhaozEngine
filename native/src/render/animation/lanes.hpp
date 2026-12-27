#pragma once

#include <array>
#include <cmath>
#include <cstddef>
#include <cstring>

#if defined(__aarch64__) || defined(_M_ARM64)
#include <arm_neon.h>
#define KHAOZ_ANIMATION_NEON 1
#elif defined(__x86_64__) || defined(_M_X64)
#include <emmintrin.h>
#else
#error "The animation lanes are written for arm64 and x64."
#endif

// The only file of the evaluator with intrinsics. Each lane is one IEEE operation in binary32, as in scalar code.
namespace khaoz::render::animation::lanes {

#if defined(KHAOZ_ANIMATION_NEON)

using four = float32x4_t;

inline four load(const float* from) noexcept { return vld1q_f32(from); }
inline void store(float* to, four value) noexcept { vst1q_f32(to, value); }
inline four load3(const float* from) noexcept {
    return vcombine_f32(vld1_f32(from), vld1_lane_f32(from + 2, vdup_n_f32(0.0F), 0));
}
inline void store3(float* to, four value) noexcept {
    vst1_f32(to, vget_low_f32(value));
    vst1q_lane_f32(to + 2, value, 2);
}
inline four splat(float value) noexcept { return vdupq_n_f32(value); }
inline four add(four a, four b) noexcept { return vaddq_f32(a, b); }
inline four mul(four a, four b) noexcept { return vmulq_f32(a, b); }
inline four div(four a, four b) noexcept { return vdivq_f32(a, b); }
// Lanes 3 2 1 0, 2 3 0 1 and 1 0 3 2.
inline four reversed(four value) noexcept { return vrev64q_f32(vextq_f32(value, value, 2)); }
inline four halves_swapped(four value) noexcept { return vextq_f32(value, value, 2); }
inline four pairs_swapped(four value) noexcept { return vrev64q_f32(value); }
// (x + y) + (z + w), the order of Vector128.Dot.
inline float dot(four a, four b) noexcept {
    const four product = vmulq_f32(a, b);
    const float32x2_t sums = vpadd_f32(vget_low_f32(product), vget_high_f32(product));
    return vget_lane_f32(vpadd_f32(sums, sums), 0);
}

// a * b + c, rounded once when Fused and twice otherwise.
template <bool Fused> inline four multiply_add(four a, four b, four c) noexcept {
    if constexpr (Fused)
        return vfmaq_f32(c, a, b);
    else
        return vaddq_f32(vmulq_f32(a, b), c);
}

#else

using four = __m128;

inline four load(const float* from) noexcept { return _mm_loadu_ps(from); }
inline void store(float* to, four value) noexcept { _mm_storeu_ps(to, value); }
inline four load3(const float* from) noexcept { return _mm_setr_ps(from[0], from[1], from[2], 0.0F); }
inline void store3(float* to, four value) noexcept {
    std::array<float, 4> all{};
    _mm_storeu_ps(all.data(), value);
    std::memcpy(to, all.data(), 3U * sizeof(float));
}
inline four splat(float value) noexcept { return _mm_set1_ps(value); }
inline four add(four a, four b) noexcept { return _mm_add_ps(a, b); }
inline four mul(four a, four b) noexcept { return _mm_mul_ps(a, b); }
inline four div(four a, four b) noexcept { return _mm_div_ps(a, b); }
// Lanes 3 2 1 0, 2 3 0 1 and 1 0 3 2.
inline four reversed(four value) noexcept { return _mm_shuffle_ps(value, value, _MM_SHUFFLE(0, 1, 2, 3)); }
inline four halves_swapped(four value) noexcept { return _mm_shuffle_ps(value, value, _MM_SHUFFLE(1, 0, 3, 2)); }
inline four pairs_swapped(four value) noexcept { return _mm_shuffle_ps(value, value, _MM_SHUFFLE(2, 3, 0, 1)); }
// (x + y) + (z + w), the order of Vector128.Dot.
inline float dot(four a, four b) noexcept {
    const four product = _mm_mul_ps(a, b);
    const four sums = _mm_add_ps(product, pairs_swapped(product));
    return _mm_cvtss_f32(_mm_add_ss(sums, _mm_movehl_ps(sums, sums)));
}

// a * b + c, rounded once when Fused and twice otherwise. SSE2 has no fused form, so that one goes lane by lane.
template <bool Fused> inline four multiply_add(four a, four b, four c) noexcept {
    if constexpr (Fused) {
        std::array<float, 4> x{}, y{}, z{};
        _mm_storeu_ps(x.data(), a);
        _mm_storeu_ps(y.data(), b);
        _mm_storeu_ps(z.data(), c);
        for (std::size_t lane = 0; lane < x.size(); ++lane)
            x[lane] = std::fma(x[lane], y[lane], z[lane]);
        return _mm_loadu_ps(x.data());
    } else {
        return _mm_add_ps(_mm_mul_ps(a, b), c);
    }
}

#endif

} // namespace khaoz::render::animation::lanes
