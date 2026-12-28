#include "particle_images.hpp"

#include "packet_rows.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>

namespace khaoz::render {
namespace {

bool has_flag(const khaoz_render_particle& row, khaoz_render_particle_flags flag) noexcept {
    return (row.flags & static_cast<uint32_t>(flag)) != 0;
}

// .NET's unchecked float-to-int conversion saturates, including for nonfinite frame input.
int32_t managed_floor_to_int(float value) noexcept {
    if (std::isnan(value))
        return 0;
    constexpr auto min = std::numeric_limits<int32_t>::min();
    constexpr auto max = std::numeric_limits<int32_t>::max();
    if (value <= static_cast<float>(min))
        return min;
    if (value >= static_cast<float>(max))
        return max;
    return static_cast<int32_t>(std::floor(value));
}

// Both lanes and their blend, as ParticleRenderer.ResolveFrames.
frame_vec3 resolve_frames(const khaoz_render_particle& row) noexcept {
    const auto count = std::bit_cast<int32_t>(row.columns * row.rows);
    const auto frame = row.frame;
    if (count <= 1)
        return {};
    if (has_flag(row, KHAOZ_RENDER_PARTICLE_LOOP)) {
        const auto period = static_cast<float>(count);
        const auto wrapped = frame - std::floor(frame / period) * period;
        const auto floored = managed_floor_to_int(wrapped);
        const auto a = floored >= count ? 0 : floored;
        return {static_cast<float>(a), static_cast<float>((a + 1) % count), wrapped - static_cast<float>(a)};
    }
    const auto last = static_cast<float>(count - 1);
    const auto clamped = std::clamp(frame, 0.0F, last);
    const auto a = managed_floor_to_int(clamped);
    if (a >= count - 1)
        return {last, last, 0.0F};
    return {static_cast<float>(a), static_cast<float>(a + 1), clamped - static_cast<float>(a)};
}

uint32_t motion_strength(const khaoz_render_particle& row) noexcept {
    if (row.motion_key == 0 || !(row.motion_strength > 0.0F))
        return 0;
    const auto scaled = std::min(row.motion_strength, 4.0F) * 64.0F;
    const auto base = static_cast<uint32_t>(scaled);
    const auto fraction = scaled - static_cast<float>(base);
    const bool round_up = fraction > 0.5F || (fraction == 0.5F && (base & 1u) != 0);
    return std::min(255u, base + static_cast<uint32_t>(round_up));
}

frame_vec4 pack_flip(const khaoz_render_particle& row) noexcept {
    if (row.atlas_key == 0)
        return {};
    const auto frames = resolve_frames(row);
    const auto grid = std::min(row.columns, 127u) | (std::min(row.rows, 127u) << 7u) | (motion_strength(row) << 14u) |
                      (static_cast<uint32_t>(has_flag(row, KHAOZ_RENDER_PARTICLE_FLIP_U)) << 22u) |
                      (static_cast<uint32_t>(has_flag(row, KHAOZ_RENDER_PARTICLE_FLIP_V)) << 23u);
    return {frames[0], frames[1], frames[2], static_cast<float>(grid)};
}

} // namespace

void particle_images::pack(std::span<const std::byte> rows, const khaoz_render_effect_settings& settings,
                           const khaoz_render_frame_view& view, const khaoz_render_post_settings& post,
                           std::span<const float, 16> raster, bool fog) {
    static_assert(sizeof(khaoz_render_particle) == 112);
    static_assert(sizeof(khaoz_render_effect_settings) == 160);

    runs.clear();
    order_.clear();
    const auto count = packet_row_count<khaoz_render_particle>(rows);
    instances.resize(count);
    if (count == 0)
        return;

    std::ranges::copy(raster, frame.begin());
    std::ranges::copy(settings.particle_inverse_raster, frame.begin() + 16);
    std::ranges::copy(settings.particle_right, frame.begin() + 32);
    std::ranges::copy(settings.particle_up, frame.begin() + 36);
    const auto eye = xyz(view.camera_position);
    const auto origin = xyz(view.render_origin);
    const auto relative_eye = eye - origin;
    frame[40] = relative_eye[0];
    frame[41] = relative_eye[1];
    frame[42] = relative_eye[2];
    frame[43] = view.effect_time_seconds;
    frame[44] = managed_max(settings.particle_soft_fade, 0.0F);
    frame[45] = settings.particle_full_quality != 0 ? 1.0F : 0.0F;
    frame[46] = post.clear_color[0];
    frame[47] = fog ? 1.0F : 0.0F;

    order_.reserve(count);
    const auto forward = xyz(settings.camera_forward);
    for (std::size_t i = 0; i < count; ++i)
        order_.push_back({effect_depth(xyz(packet_row<khaoz_render_particle>(rows, i).center), eye, forward), i});
    sort_effect_depth(order_);

    for (std::size_t i = 0; i < count; ++i) {
        const auto row = packet_row<khaoz_render_particle>(rows, order_[i].index);
        const auto atlas = static_cast<uint32_t>(row.atlas_key);
        const auto motion = static_cast<uint32_t>(row.motion_key);
        if (runs.empty() || runs.back().atlas_key != atlas || runs.back().motion_key != motion)
            runs.push_back({atlas, motion, static_cast<uint32_t>(i), 0});
        ++runs.back().instance_count;
        const auto flip = pack_flip(row);
        const auto position = xyz(row.center) - origin;
        const auto additive = has_flag(row, KHAOZ_RENDER_PARTICLE_ADDITIVE) ? 1.0F : 0.0F;
        instances[i] = {
            position[0],     position[1],     position[2],     row.size,
            row.velocity[0], row.velocity[1], row.velocity[2], row.rotation,
            row.color[0],    row.color[1],    row.color[2],    row.color[3],
            row.shape[0],    row.shape[1],    row.shape[2],    row.shape[3],
            row.stretch,     additive,        row.orientation, row.soft_fade_scale <= 0.0F ? 1.0F : row.soft_fade_scale,
            flip[0],         flip[1],         flip[2],         flip[3]};
    }
}

} // namespace khaoz::render
