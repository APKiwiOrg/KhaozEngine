#include "temporal_resolve_images.hpp"

#include <algorithm>
#include <cmath>
#include <optional>

namespace khaoz::render {
namespace {

using float4x4 = std::span<const float, 16>;
using double4x4 = std::array<double, 16>;

constexpr std::array<float, 16> identity{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1};
constexpr std::size_t background_lane = 16;
constexpr std::size_t projection_lane = 32;
constexpr std::size_t display_over_internal_lane = 54;
constexpr std::size_t readable_lane = 55;
constexpr std::size_t camera_travel_lane = 62;

struct reprojection {
    std::array<float, 16> scene;
    std::array<float, 16> background;
};

double4x4 widen(float4x4 matrix) noexcept {
    double4x4 result{};
    std::ranges::copy(matrix, result.begin());
    return result;
}

double4x4 rotation_only(float4x4 view) noexcept {
    auto result = widen(view);
    result[12] = result[13] = result[14] = 0.0;
    return result;
}

std::array<float, 16> narrow(const double4x4& matrix) noexcept {
    std::array<float, 16> result{};
    std::ranges::transform(matrix, result.begin(), [](double value) { return static_cast<float>(value); });
    return result;
}

double4x4 multiply(const double4x4& a, const double4x4& b) noexcept {
    double4x4 result{};
    for (std::size_t row = 0; row < 16; row += 4)
        for (std::size_t column = 0; column < 4; ++column)
            result[row + column] = a[row] * b[column] + a[row + 1] * b[4 + column] + a[row + 2] * b[8 + column] +
                                   a[row + 3] * b[12 + column];
    return result;
}

// The operand order matches the managed cofactor expansion, because the packed bytes are compared.
std::optional<double4x4> invert(const double4x4& source) noexcept {
    const auto [a, b, c, d, e, f, g, h, i, j, k, l, m, n, o, p] = source;
    const double kp_lo = k * p - l * o;
    const double jp_ln = j * p - l * n;
    const double jo_kn = j * o - k * n;
    const double ip_lm = i * p - l * m;
    const double io_km = i * o - k * m;
    const double in_jm = i * n - j * m;
    const double a11 = f * kp_lo - g * jp_ln + h * jo_kn;
    const double a12 = -(e * kp_lo - g * ip_lm + h * io_km);
    const double a13 = e * jp_ln - f * ip_lm + h * in_jm;
    const double a14 = -(e * jo_kn - f * io_km + g * in_jm);
    const double determinant = a * a11 + b * a12 + c * a13 + d * a14;
    if (!(std::abs(determinant) > 0.0) || !std::isfinite(determinant))
        return std::nullopt;

    const double s = 1.0 / determinant;
    const double gp_ho = g * p - h * o;
    const double fp_hn = f * p - h * n;
    const double fo_gn = f * o - g * n;
    const double ep_hm = e * p - h * m;
    const double eo_gm = e * o - g * m;
    const double en_fm = e * n - f * m;
    const double gl_hk = g * l - h * k;
    const double fl_hj = f * l - h * j;
    const double fk_gj = f * k - g * j;
    const double el_hi = e * l - h * i;
    const double ek_gi = e * k - g * i;
    const double ej_fi = e * j - f * i;
    return double4x4{a11 * s,
                     -(b * kp_lo - c * jp_ln + d * jo_kn) * s,
                     (b * gp_ho - c * fp_hn + d * fo_gn) * s,
                     -(b * gl_hk - c * fl_hj + d * fk_gj) * s,
                     a12 * s,
                     (a * kp_lo - c * ip_lm + d * io_km) * s,
                     -(a * gp_ho - c * ep_hm + d * eo_gm) * s,
                     (a * gl_hk - c * el_hi + d * ek_gi) * s,
                     a13 * s,
                     -(a * jp_ln - b * ip_lm + d * in_jm) * s,
                     (a * fp_hn - b * ep_hm + d * en_fm) * s,
                     -(a * fl_hj - b * el_hi + d * ej_fi) * s,
                     a14 * s,
                     (a * jo_kn - b * io_km + c * in_jm) * s,
                     -(a * fo_gn - b * eo_gm + c * en_fm) * s,
                     (a * fk_gj - b * ek_gi + c * ej_fi) * s};
}

// Maps (ndc.xy * w, linear depth, 1) to view space, where w is the linear depth for a perspective projection.
std::optional<double4x4> unprojection(float4x4 projection) noexcept {
    const double sx = projection[0];
    const double sy = projection[5];
    if (!(std::abs(sx) > 0.0) || !(std::abs(sy) > 0.0) || !std::isfinite(sx) || !std::isfinite(sy))
        return std::nullopt;
    return double4x4{1.0 / sx,
                     0.0,
                     0.0,
                     0.0,
                     0.0,
                     1.0 / sy,
                     0.0,
                     0.0,
                     static_cast<double>(projection[8]) / sx,
                     static_cast<double>(projection[9]) / sy,
                     -1.0,
                     0.0,
                     static_cast<double>(-projection[12]) / sx,
                     static_cast<double>(-projection[13]) / sy,
                     0.0,
                     1.0};
}

std::optional<reprojection> reproject(const khaoz_render_frame_view& current,
                                      const khaoz_render_frame_view& previous) noexcept {
    const auto clip_to_view = unprojection(current.projection);
    const auto inverse_view = invert(widen(current.view));
    if (!clip_to_view || !inverse_view)
        return std::nullopt;
    const auto inverse_rotation = invert(multiply(rotation_only(current.view), widen(current.projection)));
    if (!inverse_rotation)
        return std::nullopt;
    const auto view_change = multiply(*inverse_view, widen(previous.view));
    const auto rotation_then = multiply(rotation_only(previous.view), widen(previous.projection));
    return reprojection{narrow(multiply(*clip_to_view, view_change)),
                        narrow(multiply(*inverse_rotation, rotation_then))};
}

std::array<float, 4> depth_parameters(float4x4 projection) noexcept {
    const float near = projection[14] / projection[10];
    if (std::abs(projection[11]) > 1e-6F)
        return {1.0F, near, projection[14] / (projection[10] + 1.0F), 0.0F};
    return {0.0F, near, (projection[14] - 1.0F) / projection[10], 0.0F};
}

} // namespace

void temporal_resolve_images::pack(const temporal_frame& frame, const khaoz_render_frame_view& view,
                                   const khaoz_render_post_settings& post,
                                   const khaoz_render_temporal_resolve_settings& settings) noexcept {
    active = frame.resolve();
    if (!active)
        return;
    const auto& previous = frame.primary.previous;
    const auto reads =
        frame.primary.diagnostics.history_valid != 0 && previous ? reproject(view, *previous) : std::nullopt;
    const auto extent = [](int32_t pixels) { return static_cast<float>(std::max(1, pixels)); };
    const float internal_width = extent(view.internal_width);
    const float internal_height = extent(view.internal_height);
    const float display_width = extent(view.display_width);
    const float display_height = extent(view.display_height);

    std::ranges::copy(view.projection, projection_.begin());
    std::ranges::copy(reads ? reads->scene : identity, resolve.begin());
    std::ranges::copy(reads ? reads->background : identity, resolve.begin() + background_lane);
    std::ranges::copy(reads ? previous->projection : view.projection, resolve.begin() + projection_lane);
    depth_store = depth_parameters(view.projection);
    const std::array lanes{internal_width,
                           internal_height,
                           display_width,
                           display_height,
                           view.jitter_pixels[0],
                           view.jitter_pixels[1],
                           std::max(1.0F, std::max(display_width / internal_width, display_height / internal_height)),
                           reads ? 1.0F : 0.0F,
                           depth_store[0],
                           depth_store[1],
                           depth_store[2],
                           depth_store[3],
                           0.0F,
                           post.background == KHAOZ_RENDER_BACKGROUND_STARFIELD ? 1.0F : 0.0F,
                           reads ? settings.camera_travel : 0.0F,
                           0.0F};
    std::ranges::copy(lanes, resolve.begin() + 48);
}

bool temporal_resolve_images::readable() const noexcept { return resolve[readable_lane] > 0.0F; }

bool temporal_resolve_images::upscales() const noexcept { return resolve[display_over_internal_lane] > 1.0F; }

std::array<float, 64> temporal_resolve_images::without_history() const noexcept {
    auto result = resolve;
    std::ranges::copy(identity, result.begin());
    std::ranges::copy(identity, result.begin() + background_lane);
    std::ranges::copy(projection_, result.begin() + projection_lane);
    result[readable_lane] = 0.0F;
    result[camera_travel_lane] = 0.0F;
    return result;
}

bool temporal_resolve_images::image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept {
    if (kind == KHAOZ_RENDER_IMAGE_TEMPORAL_RESOLVE)
        bytes = std::as_bytes(std::span{resolve});
    else if (kind == KHAOZ_RENDER_IMAGE_TEMPORAL_DEPTH_STORE)
        bytes = std::as_bytes(std::span{depth_store});
    else
        return false;
    if (!active)
        bytes = {};
    return true;
}

temporal_uniform_images recorded_uniforms(const temporal_resolve_images& packed, bool history_valid,
                                          const visibility_read& visibility) noexcept {
    const bool readable = history_valid && packed.readable();
    return {history_valid ? packed.resolve : packed.without_history(),
            {visibility.jitter[0], visibility.jitter[1], visibility.ready && readable ? 1.0F : 0.0F, 0.0F},
            readable};
}

} // namespace khaoz::render
