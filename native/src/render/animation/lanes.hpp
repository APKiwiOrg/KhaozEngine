#pragma once

#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>

#if defined(_MSC_VER) && !defined(__clang__)
#define KHAOZ_ANIMATION_INLINE __forceinline
#else
#define KHAOZ_ANIMATION_INLINE inline __attribute__((always_inline))
#endif

#if defined(__aarch64__) || defined(_M_ARM64)
#include <arm_neon.h>
#define KHAOZ_ANIMATION_NEON 1
#define KHAOZ_ANIMATION_FMA_TARGET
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

// The only file of the evaluator with intrinsics.
namespace khaoz::render::animation::lanes {

// How a * b + c is computed: rounded twice, or once by the processor's instruction, or once by std::fma where the
// processor has no such instruction. The last two give the same bits.
enum class form { two_step, fused_fast, fused_slow };

#if defined(KHAOZ_ANIMATION_NEON)

using four = float32x4_t;

using sine_block = float64x2_t;

static KHAOZ_ANIMATION_INLINE sine_block widen_low(four value) noexcept { return vcvt_f64_f32(vget_low_f32(value)); }
static KHAOZ_ANIMATION_INLINE sine_block widen_high(four value) noexcept { return vcvt_high_f64_f32(value); }
static KHAOZ_ANIMATION_INLINE four narrow(sine_block low, sine_block high) noexcept {
    return vcvt_high_f32_f64(vcvt_f32_f64(low), high);
}
static KHAOZ_ANIMATION_INLINE sine_block splat_double(double value) noexcept { return vdupq_n_f64(value); }
static KHAOZ_ANIMATION_INLINE sine_block mul(sine_block a, sine_block b) noexcept { return vmulq_f64(a, b); }
static KHAOZ_ANIMATION_INLINE sine_block fused_add(sine_block a, sine_block b, sine_block c) noexcept {
    return vfmaq_f64(c, a, b);
}
static KHAOZ_ANIMATION_INLINE double fused_add(double a, double b, double c) noexcept {
    return vgetq_lane_f64(fused_add(splat_double(a), splat_double(b), splat_double(c)), 0);
}
static KHAOZ_ANIMATION_INLINE double sqrt_double(double value) noexcept {
    return vgetq_lane_f64(vsqrtq_f64(splat_double(value)), 0);
}
static KHAOZ_ANIMATION_INLINE four and_bits(four a, four b) noexcept {
    return vreinterpretq_f32_u32(vandq_u32(vreinterpretq_u32_f32(a), vreinterpretq_u32_f32(b)));
}
static KHAOZ_ANIMATION_INLINE four bits_at_most(four value, std::uint32_t bits) noexcept {
    return vreinterpretq_f32_u32(vcleq_u32(vreinterpretq_u32_f32(value), vdupq_n_u32(bits)));
}
static KHAOZ_ANIMATION_INLINE four equal_bits(four a, four b) noexcept {
    return vreinterpretq_f32_u32(vceqq_u32(vreinterpretq_u32_f32(a), vreinterpretq_u32_f32(b)));
}
static KHAOZ_ANIMATION_INLINE unsigned mask_bits(four value) noexcept {
    const uint32x4_t positions{1U, 2U, 4U, 8U};
    return vaddvq_u32(vandq_u32(vreinterpretq_u32_f32(value), positions));
}

static KHAOZ_ANIMATION_INLINE four load(const float* from) noexcept { return vld1q_f32(from); }
static KHAOZ_ANIMATION_INLINE void store(float* to, four value) noexcept { vst1q_f32(to, value); }
static KHAOZ_ANIMATION_INLINE four load3(const float* from) noexcept {
    return vcombine_f32(vld1_f32(from), vld1_lane_f32(from + 2, vdup_n_f32(0.0F), 0));
}
static KHAOZ_ANIMATION_INLINE void store3(float* to, four value) noexcept {
    vst1_f32(to, vget_low_f32(value));
    vst1q_lane_f32(to + 2, value, 2);
}
static KHAOZ_ANIMATION_INLINE four splat(float value) noexcept { return vdupq_n_f32(value); }
static KHAOZ_ANIMATION_INLINE four set(float x, float y, float z, float w) noexcept {
    return vsetq_lane_f32(w, vsetq_lane_f32(z, vsetq_lane_f32(y, splat(x), 1), 2), 3);
}
template <int Lane> static KHAOZ_ANIMATION_INLINE float get(four value) noexcept { return vgetq_lane_f32(value, Lane); }
template <int Lane> static KHAOZ_ANIMATION_INLINE four broadcast(four value) noexcept {
    return vdupq_laneq_f32(value, Lane);
}
static KHAOZ_ANIMATION_INLINE four sqrt_broadcast(float value) noexcept { return vsqrtq_f32(splat(value)); }
static KHAOZ_ANIMATION_INLINE bool all_finite(four a, four b, four c, four d) noexcept {
    const auto finite = [](four value) {
        return vcltq_u32(vandq_u32(vreinterpretq_u32_f32(value), vdupq_n_u32(0x7FFFFFFF)), vdupq_n_u32(0x7F800000));
    };
    return vminvq_u32(vandq_u32(vandq_u32(finite(a), finite(b)), vandq_u32(finite(c), finite(d)))) != 0;
}
static KHAOZ_ANIMATION_INLINE four add(four a, four b) noexcept { return vaddq_f32(a, b); }
static KHAOZ_ANIMATION_INLINE four clear_zero_sign(four value) noexcept {
    return vreinterpretq_f32_u32(vbicq_u32(vreinterpretq_u32_f32(value), vceqzq_f32(value)));
}
static KHAOZ_ANIMATION_INLINE four sub(four a, four b) noexcept { return vsubq_f32(a, b); }
static KHAOZ_ANIMATION_INLINE four mul(four a, four b) noexcept { return vmulq_f32(a, b); }
static KHAOZ_ANIMATION_INLINE four div(four a, four b) noexcept { return vdivq_f32(a, b); }
// Lanes 3 2 1 0, 2 3 0 1 and 1 0 3 2.
static KHAOZ_ANIMATION_INLINE four reversed(four value) noexcept { return vrev64q_f32(vextq_f32(value, value, 2)); }
static KHAOZ_ANIMATION_INLINE four halves_swapped(four value) noexcept { return vextq_f32(value, value, 2); }
static KHAOZ_ANIMATION_INLINE four pairs_swapped(four value) noexcept { return vrev64q_f32(value); }
// (x + y) + (z + w), the order of Vector128.Dot.
static KHAOZ_ANIMATION_INLINE float dot(four a, four b) noexcept {
    const four product = vmulq_f32(a, b);
    const float32x2_t sums = vpadd_f32(vget_low_f32(product), vget_high_f32(product));
    return vget_lane_f32(vpadd_f32(sums, sums), 0);
}

static inline bool processor_has_fused_multiply_add() noexcept { return true; }

#else

using four = __m128;

#if !defined(_MSC_VER)
#define KHAOZ_ANIMATION_AVX_SINE 1

using sine_block = __m256d;

KHAOZ_ANIMATION_FMA_TARGET static KHAOZ_ANIMATION_INLINE sine_block widen_sine(four value) noexcept {
    return _mm256_cvtps_pd(value);
}
KHAOZ_ANIMATION_FMA_TARGET static KHAOZ_ANIMATION_INLINE four narrow(sine_block value) noexcept {
    return _mm256_cvtpd_ps(value);
}
KHAOZ_ANIMATION_FMA_TARGET static KHAOZ_ANIMATION_INLINE sine_block splat_double(double value) noexcept {
    return _mm256_set1_pd(value);
}
KHAOZ_ANIMATION_FMA_TARGET static KHAOZ_ANIMATION_INLINE sine_block mul(sine_block a, sine_block b) noexcept {
    return _mm256_mul_pd(a, b);
}
KHAOZ_ANIMATION_FMA_TARGET static KHAOZ_ANIMATION_INLINE sine_block fused_add(sine_block a, sine_block b,
                                                                              sine_block c) noexcept {
    return _mm256_fmadd_pd(a, b, c);
}
#else
using sine_block = __m128d;

static KHAOZ_ANIMATION_INLINE sine_block widen_low(four value) noexcept { return _mm_cvtps_pd(value); }
static KHAOZ_ANIMATION_INLINE sine_block widen_high(four value) noexcept {
    return _mm_cvtps_pd(_mm_movehl_ps(value, value));
}
static KHAOZ_ANIMATION_INLINE four narrow(sine_block low, sine_block high) noexcept {
    return _mm_movelh_ps(_mm_cvtpd_ps(low), _mm_cvtpd_ps(high));
}
static KHAOZ_ANIMATION_INLINE sine_block splat_double(double value) noexcept { return _mm_set1_pd(value); }
static KHAOZ_ANIMATION_INLINE sine_block mul(sine_block a, sine_block b) noexcept { return _mm_mul_pd(a, b); }
static KHAOZ_ANIMATION_INLINE sine_block fused_add(sine_block a, sine_block b, sine_block c) noexcept {
#if defined(_MSC_VER) && !defined(__clang__)
    return _mm_fmadd_pd(a, b, c);
#else
    __asm__("vfmadd231pd {%2, %1, %0|%0, %1, %2}" : "+x"(c) : "x"(a), "x"(b));
    return c;
#endif
}
#endif

static KHAOZ_ANIMATION_INLINE double fused_add(double a, double b, double c) noexcept {
#if defined(_MSC_VER) && !defined(__clang__)
    return _mm_cvtsd_f64(_mm_fmadd_sd(_mm_set_sd(a), _mm_set_sd(b), _mm_set_sd(c)));
#else
    __asm__("vfmadd231sd {%2, %1, %0|%0, %1, %2}" : "+x"(c) : "x"(a), "x"(b));
    return c;
#endif
}
static KHAOZ_ANIMATION_INLINE double sqrt_double(double value) noexcept {
    return _mm_cvtsd_f64(_mm_sqrt_sd(_mm_setzero_pd(), _mm_set_sd(value)));
}
static KHAOZ_ANIMATION_INLINE four and_bits(four a, four b) noexcept { return _mm_and_ps(a, b); }
static KHAOZ_ANIMATION_INLINE four bits_at_most(four value, std::uint32_t bits) noexcept {
    const auto sign = _mm_set1_epi32(std::bit_cast<std::int32_t>(0x80000000U));
    const auto limit = _mm_set1_epi32(std::bit_cast<std::int32_t>((bits + 1U) ^ 0x80000000U));
    return _mm_castsi128_ps(_mm_cmpgt_epi32(limit, _mm_xor_si128(_mm_castps_si128(value), sign)));
}
static KHAOZ_ANIMATION_INLINE four equal_bits(four a, four b) noexcept {
    return _mm_castsi128_ps(_mm_cmpeq_epi32(_mm_castps_si128(a), _mm_castps_si128(b)));
}
static KHAOZ_ANIMATION_INLINE unsigned mask_bits(four value) noexcept {
    return static_cast<unsigned>(_mm_movemask_ps(value));
}

static KHAOZ_ANIMATION_INLINE four load(const float* from) noexcept { return _mm_loadu_ps(from); }
static KHAOZ_ANIMATION_INLINE void store(float* to, four value) noexcept { _mm_storeu_ps(to, value); }
static KHAOZ_ANIMATION_INLINE four load3(const float* from) noexcept {
    std::int64_t xy;
    std::memcpy(&xy, from, sizeof(xy));
    return _mm_movelh_ps(_mm_castsi128_ps(_mm_cvtsi64_si128(xy)), _mm_load_ss(from + 2));
}
static KHAOZ_ANIMATION_INLINE void store3(float* to, four value) noexcept {
    const std::int64_t xy = _mm_cvtsi128_si64(_mm_castps_si128(value));
    std::memcpy(to, &xy, sizeof(xy));
    _mm_store_ss(to + 2, _mm_movehl_ps(value, value));
}
static KHAOZ_ANIMATION_INLINE four splat(float value) noexcept { return _mm_set1_ps(value); }
static KHAOZ_ANIMATION_INLINE four set(float x, float y, float z, float w) noexcept { return _mm_setr_ps(x, y, z, w); }
template <int Lane> static KHAOZ_ANIMATION_INLINE four broadcast(four value) noexcept {
    return _mm_shuffle_ps(value, value, _MM_SHUFFLE(Lane, Lane, Lane, Lane));
}
template <int Lane> static KHAOZ_ANIMATION_INLINE float get(four value) noexcept {
    return _mm_cvtss_f32(broadcast<Lane>(value));
}
static KHAOZ_ANIMATION_INLINE four sqrt_broadcast(float value) noexcept {
    return broadcast<0>(_mm_sqrt_ss(_mm_set_ss(value)));
}
static KHAOZ_ANIMATION_INLINE bool all_finite(four a, four b, four c, four d) noexcept {
    const auto finite = [](four value) {
        return _mm_cmpgt_epi32(_mm_set1_epi32(0x7F800000),
                               _mm_and_si128(_mm_castps_si128(value), _mm_set1_epi32(0x7FFFFFFF)));
    };
    const auto mask = _mm_and_si128(_mm_and_si128(finite(a), finite(b)), _mm_and_si128(finite(c), finite(d)));
    return _mm_movemask_ps(_mm_castsi128_ps(mask)) == 15;
}
static KHAOZ_ANIMATION_INLINE four add(four a, four b) noexcept { return _mm_add_ps(a, b); }
static KHAOZ_ANIMATION_INLINE four clear_zero_sign(four value) noexcept {
    return _mm_and_ps(value, _mm_cmpneq_ps(value, _mm_setzero_ps()));
}
static KHAOZ_ANIMATION_INLINE four sub(four a, four b) noexcept { return _mm_sub_ps(a, b); }
static KHAOZ_ANIMATION_INLINE four mul(four a, four b) noexcept { return _mm_mul_ps(a, b); }
static KHAOZ_ANIMATION_INLINE four div(four a, four b) noexcept { return _mm_div_ps(a, b); }
// Lanes 3 2 1 0, 2 3 0 1 and 1 0 3 2.
static KHAOZ_ANIMATION_INLINE four reversed(four value) noexcept {
    return _mm_shuffle_ps(value, value, _MM_SHUFFLE(0, 1, 2, 3));
}
static KHAOZ_ANIMATION_INLINE four halves_swapped(four value) noexcept {
    return _mm_shuffle_ps(value, value, _MM_SHUFFLE(1, 0, 3, 2));
}
static KHAOZ_ANIMATION_INLINE four pairs_swapped(four value) noexcept {
    return _mm_shuffle_ps(value, value, _MM_SHUFFLE(2, 3, 0, 1));
}
// (x + y) + (z + w), the order of Vector128.Dot.
static KHAOZ_ANIMATION_INLINE float dot(four a, four b) noexcept {
    const four product = _mm_mul_ps(a, b);
    const four sums = _mm_add_ps(product, pairs_swapped(product));
    return _mm_cvtss_f32(_mm_add_ss(sums, _mm_movehl_ps(sums, sums)));
}

// FMA instructions are VEX encoded, so the system has to save the AVX registers too.
static inline bool processor_has_fused_multiply_add() noexcept {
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
static inline form form_for(bool fused) noexcept {
    static const bool fast = processor_has_fused_multiply_add();
    if (!fused)
        return form::two_step;
    return fast ? form::fused_fast : form::fused_slow;
}

template <form Form> static KHAOZ_ANIMATION_INLINE four multiply_add(four a, four b, four c) noexcept {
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
#elif defined(_MSC_VER) && !defined(__clang__)
        return _mm_fmadd_ps(a, b, c);
#else
        // The intrinsic's target attribute prevents inlining into a baseline kernel before it reaches the FMA pass.
        __asm__("vfmadd231ps {%2, %1, %0|%0, %1, %2}" : "+x"(c) : "x"(a), "x"(b));
        return c;
#endif
    }
}

struct matrix_rows {
    four x;
    four y;
    four z;
    four w;
};

static KHAOZ_ANIMATION_INLINE matrix_rows load_matrix(const float* from) noexcept {
    return {load(from), load(from + 4), load(from + 8), load(from + 12)};
}

static KHAOZ_ANIMATION_INLINE void store_matrix(float* to, const matrix_rows& rows) noexcept {
    store(to, rows.x);
    store(to + 4, rows.y);
    store(to + 8, rows.z);
    store(to + 12, rows.w);
}

// One row of frame_multiply, with the summands in runtime order.
template <form Form>
static KHAOZ_ANIMATION_INLINE four transform_row(four coefficients, const matrix_rows& rows) noexcept {
    four value = mul(rows.x, broadcast<0>(coefficients));
    value = multiply_add<Form>(rows.y, broadcast<1>(coefficients), value);
    value = multiply_add<Form>(rows.z, broadcast<2>(coefficients), value);
    return multiply_add<Form>(rows.w, broadcast<3>(coefficients), value);
}

template <form Form>
static KHAOZ_ANIMATION_INLINE matrix_rows multiply_matrix(const matrix_rows& left, const matrix_rows& right) noexcept {
    return {transform_row<Form>(left.x, right), transform_row<Form>(left.y, right), transform_row<Form>(left.z, right),
            transform_row<Form>(left.w, right)};
}

// Vector3.Lerp fuses the term using from.
template <form Form> static KHAOZ_ANIMATION_INLINE four lerp(four from, four to, float amount) noexcept {
    return multiply_add<Form>(from, splat(1.0F - amount), mul(to, splat(amount)));
}

} // namespace khaoz::render::animation::lanes
