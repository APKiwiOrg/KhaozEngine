#pragma once

#include <array>
#include <cmath>
#include <cstddef>
#include <cstring>

#if defined(__aarch64__) || defined(_M_ARM64)
#include <arm_neon.h>
#define KHAOZ_ANIMATION_NEON 1
#elif defined(__x86_64__) || defined(_M_X64)
#include <immintrin.h>
#if defined(_MSC_VER) && !defined(__clang__)
#include <intrin.h>
#define KHAOZ_ANIMATION_FMA_TARGET
#else
#define KHAOZ_ANIMATION_FMA_TARGET __attribute__((target("fma")))
#endif
#else
#error "The animation lanes are written for arm64 and x64."
#endif

// The only file of the evaluator with intrinsics. Each lane is one IEEE operation in binary32, as in scalar code.
namespace khaoz::render::animation::lanes {

// How a * b + c is computed: rounded twice, or once by the processor's instruction, or once by std::fma where the
// processor has no such instruction. The last two give the same bits.
enum class form { two_step, fused_fast, fused_slow };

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

inline bool processor_has_fused_multiply_add() noexcept { return true; }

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

// FMA instructions are VEX encoded, so the system has to save the AVX registers too.
inline bool processor_has_fused_multiply_add() noexcept {
#if defined(_MSC_VER) && !defined(__clang__)
    std::array<int, 4> registers{};
    __cpuid(registers.data(), 1);
    constexpr int needed = (1 << 12) | (1 << 27) | (1 << 28);
    return (registers[2] & needed) == needed && (_xgetbv(0) & 6U) == 6U;
#else
    return __builtin_cpu_supports("fma") != 0;
#endif
}

#endif

// The form every fused batch of this process uses, chosen once.
inline form form_for(bool fused) noexcept {
    static const bool fast = processor_has_fused_multiply_add();
    if (!fused)
        return form::two_step;
    return fast ? form::fused_fast : form::fused_slow;
}

template <form Form> inline four multiply_add(four a, four b, four c) noexcept {
    if constexpr (Form == form::two_step) {
        return add(mul(a, b), c);
    } else if constexpr (Form == form::fused_slow) {
        std::array<float, 4> x{}, y{}, z{};
        store(x.data(), a);
        store(y.data(), b);
        store(z.data(), c);
        for (std::size_t lane = 0; lane < x.size(); ++lane)
            x[lane] = std::fma(x[lane], y[lane], z[lane]);
        return load(x.data());
    } else {
#if defined(KHAOZ_ANIMATION_NEON)
        return vfmaq_f32(c, a, b);
#else
        static_assert(Form != form::fused_fast, "x64 has its fast form in kernels of their own");
#endif
    }
}

// The row transform of frame_multiply for two 4x4 row-major matrices.
template <form Form> inline void matrix_product(const float* left, const float* right, float* out) noexcept {
    const four first = load(right);
    const four second = load(right + 4);
    const four third = load(right + 8);
    const four fourth = load(right + 12);
    for (std::size_t row = 0; row < 16; row += 4) {
        four value = mul(first, splat(left[row]));
        value = multiply_add<Form>(second, splat(left[row + 1]), value);
        value = multiply_add<Form>(third, splat(left[row + 2]), value);
        value = multiply_add<Form>(fourth, splat(left[row + 3]), value);
        store(out + row, value);
    }
}

// Vector3.Lerp: from * (1 - amount) + to * amount, with from the fused operand.
template <form Form> inline void lerp3(const float* from, const float* to, float amount, float* out) noexcept {
    const four scaled = mul(load3(to), splat(amount));
    store3(out, multiply_add<Form>(load3(from), splat(1.0F - amount), scaled));
}

#if !defined(KHAOZ_ANIMATION_NEON)

// The two kernels again for processors with FMA, entered only when form_for chose the fast form.
template <>
KHAOZ_ANIMATION_FMA_TARGET inline void matrix_product<form::fused_fast>(const float* left, const float* right,
                                                                        float* out) noexcept {
    const four first = _mm_loadu_ps(right);
    const four second = _mm_loadu_ps(right + 4);
    const four third = _mm_loadu_ps(right + 8);
    const four fourth = _mm_loadu_ps(right + 12);
    for (std::size_t row = 0; row < 16; row += 4) {
        four value = _mm_mul_ps(first, _mm_set1_ps(left[row]));
        value = _mm_fmadd_ps(second, _mm_set1_ps(left[row + 1]), value);
        value = _mm_fmadd_ps(third, _mm_set1_ps(left[row + 2]), value);
        value = _mm_fmadd_ps(fourth, _mm_set1_ps(left[row + 3]), value);
        _mm_storeu_ps(out + row, value);
    }
}

template <>
KHAOZ_ANIMATION_FMA_TARGET inline void lerp3<form::fused_fast>(const float* from, const float* to, float amount,
                                                               float* out) noexcept {
    const four scaled = _mm_mul_ps(load3(to), _mm_set1_ps(amount));
    store3(out, _mm_fmadd_ps(load3(from), _mm_set1_ps(1.0F - amount), scaled));
}

#endif

} // namespace khaoz::render::animation::lanes
