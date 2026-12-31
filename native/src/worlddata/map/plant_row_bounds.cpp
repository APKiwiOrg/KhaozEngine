#include "plant_row_bounds.hpp"

#include "managed_order.hpp"

#include "common/fp_scope.hpp"

#include <array>
#include <cstddef>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

namespace lanes = render::animation::lanes;
using lanes::form;
using lanes::four;

// SSE gives back its second operand for two zeros, Math.Min and Math.Max order them.
#if defined(KHAOZ_ANIMATION_NEON)
static KHAOZ_ANIMATION_INLINE four lesser(four a, four b) noexcept { return vminq_f32(a, b); }
static KHAOZ_ANIMATION_INLINE four greater(four a, four b) noexcept { return vmaxq_f32(a, b); }
#else
static KHAOZ_ANIMATION_INLINE four lesser(four a, four b) noexcept {
    return _mm_or_ps(_mm_min_ps(a, b), _mm_min_ps(b, a));
}
static KHAOZ_ANIMATION_INLINE four greater(four a, four b) noexcept {
    return _mm_and_ps(_mm_max_ps(a, b), _mm_max_ps(b, a));
}
#endif

struct four_corners {
    four a;
    four b;
    four c;
    four d;
};

struct corner_box {
    four low;
    four high;
};

// Vector3.Transform adds the products of x, y and z in this order and the translation with a plain sum. Corners with
// the same x, or the same x and y, share those steps.
template <form Form>
static KHAOZ_ANIMATION_INLINE four_corners raised(const lanes::matrix_rows& pose, const four_corners& edges,
                                                  four height) noexcept {
    return {lanes::add(lanes::multiply_add<Form>(pose.z, height, edges.a), pose.w),
            lanes::add(lanes::multiply_add<Form>(pose.z, height, edges.b), pose.w),
            lanes::add(lanes::multiply_add<Form>(pose.z, height, edges.c), pose.w),
            lanes::add(lanes::multiply_add<Form>(pose.z, height, edges.d), pose.w)};
}

template <form Form>
static KHAOZ_ANIMATION_INLINE bool posed_box(const plant_model_extent& extent, const tiles::world_matrix& transform,
                                             corner_box& box) noexcept {
    const auto& [x, y, z, translation] = transform.rows;
    const lanes::matrix_rows pose{lanes::load(x.data()), lanes::load(y.data()), lanes::load(z.data()),
                                  lanes::load(translation.data())};
    const auto units = extent.units_to_metres;
    const four left = lanes::mul(pose.x, lanes::splat(extent.minimum.x * units));
    const four right = lanes::mul(pose.x, lanes::splat(extent.maximum.x * units));
    const four bottom = lanes::splat(extent.minimum.y * units), top = lanes::splat(extent.maximum.y * units);
    const four_corners edges{
        lanes::multiply_add<Form>(pose.y, bottom, left), lanes::multiply_add<Form>(pose.y, bottom, right),
        lanes::multiply_add<Form>(pose.y, top, left), lanes::multiply_add<Form>(pose.y, top, right)};
    const auto low = raised<Form>(pose, edges, lanes::splat(extent.minimum.z * units));
    const auto high = raised<Form>(pose, edges, lanes::splat(extent.maximum.z * units));
    if (!lanes::all_finite(low.a, low.b, low.c, low.d) || !lanes::all_finite(high.a, high.b, high.c, high.d))
        return false;
    box.low = lesser(lesser(lesser(low.a, low.b), lesser(low.c, low.d)),
                     lesser(lesser(high.a, high.b), lesser(high.c, high.d)));
    box.high = greater(greater(greater(low.a, low.b), greater(low.c, low.d)),
                       greater(greater(high.a, high.b), greater(high.c, high.d)));
    return true;
}

template <form Form>
static KHAOZ_ANIMATION_INLINE bool rows_box(const plant_posed_rows& rows, plant_box& bounds) noexcept {
    for (std::size_t row = 0; row < rows.transforms.size(); ++row) {
        const auto& extent = *rows.extents[static_cast<std::size_t>(rows.model_indices[row])];
        corner_box box;
        if (!posed_box<Form>(extent, rows.transforms[row], box))
            return false;
        std::array<float, 3> low{}, high{};
        lanes::store3(low.data(), box.low);
        lanes::store3(high.data(), box.high);
        const double padding = extent.motion_padding;
        bounds.min_x = managed_min(bounds.min_x, low[0] - padding);
        bounds.min_y = managed_min(bounds.min_y, low[1] - padding);
        bounds.min_z = managed_min(bounds.min_z, low[2] - padding);
        bounds.max_x = managed_max(bounds.max_x, high[0] + padding);
        bounds.max_y = managed_max(bounds.max_y, high[1] + padding);
        bounds.max_z = managed_max(bounds.max_z, high[2] + padding);
    }
    return true;
}

KHAOZ_ANIMATION_FMA_TARGET bool fused_fast_box(const plant_posed_rows& rows, plant_box& bounds) noexcept {
    return rows_box<form::fused_fast>(rows, bounds);
}

} // namespace

std::optional<plant_box> plant_row_bounds(const fp::FpScope&, const plant_posed_rows& rows, form chosen) noexcept {
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    plant_box bounds{infinity, infinity, infinity, -infinity, -infinity, -infinity};
    const bool finite = chosen == form::fused_fast ? fused_fast_box(rows, bounds)
                        : chosen == form::two_step ? rows_box<form::two_step>(rows, bounds)
                                                   : rows_box<form::fused_slow>(rows, bounds);
    return finite ? std::optional(bounds) : std::nullopt;
}

} // namespace khaoz::worlddata::map
