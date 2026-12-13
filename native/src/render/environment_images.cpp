#include "environment_images.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <iterator>
#include <span>

namespace khaoz::render {
namespace {

using matrix = std::array<float, 16>;

constexpr frame_vec4 with_w(frame_vec3 vector, float w = 0.0F) noexcept { return {vector[0], vector[1], vector[2], w}; }

constexpr frame_vec4 vec4(std::span<const float, 4> vector) noexcept {
    return {vector[0], vector[1], vector[2], vector[3]};
}

constexpr frame_vec3 column(std::span<const float, 16> view, std::size_t col) noexcept {
    return {view[col], view[4 + col], view[8 + col]};
}

constexpr bool has_flag(const khaoz_render_environment_settings& settings, uint32_t flag) noexcept {
    return (settings.flags & flag) != 0;
}

float positive_or_zero(float value) noexcept { return value <= 0.0F ? 0.0F : value; }

frame_vec3 normalize(frame_vec3 vector) noexcept { return vector / std::sqrt(dot(vector, vector)); }

matrix jittered_projection(const khaoz_render_frame_view& view) noexcept {
    matrix projection{};
    std::ranges::copy(view.projection, projection.begin());
    const auto& jitter = view.jitter_clip;
    if (jitter[0] != 0.0F || jitter[1] != 0.0F) {
        for (std::size_t i = 0; i < projection.size(); i += 4) {
            projection[i] += projection[i + 3] * jitter[0];
            projection[i + 1] += projection[i + 3] * jitter[1];
        }
    }
    return projection;
}

bool is_perspective(const matrix& projection) noexcept {
    return std::abs(projection[3]) + std::abs(projection[7]) + std::abs(projection[11]) > 1e-6F;
}

frame_vec4 pack_ray(const matrix& projection) noexcept {
    return {1.0F / projection[0], 1.0F / projection[5], projection[8] / projection[0], projection[9] / projection[5]};
}

frame_vec4 pack_resolution(const khaoz_render_frame_view& view) noexcept {
    const auto width = static_cast<float>(view.internal_width);
    const auto height = static_cast<float>(view.internal_height);
    return {width > 0.0F ? 1.0F / width : 0.0F, height > 0.0F ? 1.0F / height : 0.0F,
            height > 0.0F ? width / height : 1.0F, 0.0F};
}

atmosphere_uniform pack_atmosphere(const khaoz_render_frame_view& view, const matrix& projection,
                                   const khaoz_render_environment_settings& environment,
                                   const khaoz_render_post_settings& post) noexcept {
    const auto& settings = environment.atmosphere;
    const auto& sample = environment.sample;
    const auto resolution = pack_resolution(view);
    return {
        .planet = {settings.planet_radius_km, settings.planet_radius_km + settings.atmosphere_height_km,
                   settings.world_units_per_km, settings.aerial_distance_scale},
        .rayleigh = vec4(settings.rayleigh),
        .mie = vec4(settings.mie),
        .ozone = vec4(settings.ozone),
        .ground_haze = {settings.ground_albedo, settings.haze_density, settings.haze_scale_height,
                        settings.ozone_width * 0.5F},
        .sun = with_w(normalize(xyz(sample.sun_direction)), settings.sun_illuminance),
        .moon = with_w(normalize(xyz(sample.moon_direction)), sample.moon_fraction),
        .tint = with_w(xyz(sample.tint), 1.0F),
        .floors = vec4(settings.floors),
        .camera = with_w(xyz(view.camera_position) - xyz(view.render_origin), sample.camera_height_km),
        .origin = with_w(xyz(view.render_origin)),
        .sun_transmission = vec4(sample.sun_transmission),
        .moon_transmission = vec4(sample.moon_transmission),
        .right = with_w(column(view.view, 0)),
        .up = with_w(column(view.view, 1)),
        .back = with_w(column(view.view, 2)),
        .ray = pack_ray(projection),
        .resolution = {resolution[0], resolution[1], is_perspective(projection) ? 0.0F : 1.0F, settings.sun_radius},
        .tone = {static_cast<float>((post.flags & KHAOZ_RENDER_POST_HDR) != 0), positive_or_zero(post.exposure),
                 static_cast<float>(post.tone_operator), std::clamp(post.chroma_preservation, 0.0F, 1.0F)},
        .night_tint = with_w(xyz(settings.night_tint)),
        .fog_scattering = vec4(sample.fog_scattering),
        .fog_source = with_w(xyz(sample.fog_multiple_scattering), settings.aerial_onset_distance),
        .fog_horizon = {sample.fog_horizon[0], sample.fog_horizon[1], 0.0F, 0.0F},
        .fog_shadow = {static_cast<float>(sample.key_source == KHAOZ_RENDER_ATMOSPHERE_KEY_SUN),
                       static_cast<float>(sample.key_source == KHAOZ_RENDER_ATMOSPHERE_KEY_MOON),
                       static_cast<float>(settings.aerial_shadow_samples), 0.0F},
    };
}

bool project_disc(const khaoz_render_frame_view& view, const matrix& projection, frame_vec3 direction,
                  const khaoz_render_environment_settings& environment, frame_vec4& place) noexcept {
    const auto d = normalize(direction);
    const float x = d[0] * view.view[0] + d[1] * view.view[4] + d[2] * view.view[8];
    const float y = d[0] * view.view[1] + d[1] * view.view[5] + d[2] * view.view[9];
    if (has_flag(environment, KHAOZ_RENDER_ENVIRONMENT_STYLIZED_ANCHOR)) {
        if (y <= 1e-4F)
            return false;
        place[0] = x;
        place[1] = y;
        return true;
    }
    const float z = d[0] * view.view[2] + d[1] * view.view[6] + d[2] * view.view[10];
    if (z >= -1e-4F)
        return false;
    const auto clip =
        transform({x, y, z, 0.0F}, projection, has_flag(environment, KHAOZ_RENDER_ENVIRONMENT_FUSED_TRANSFORMS));
    if (clip[3] <= 1e-6F)
        return false;
    place[0] = clip[0] / clip[3];
    place[1] = clip[1] / clip[3];
    return true;
}

frame_vec3 disc_direction(frame_vec3 direction, bool opposite) noexcept {
    if (dot(direction, direction) < 1e-12F)
        return {0.0F, 1.0F, 0.0F};
    const auto unit = normalize(direction);
    return opposite ? frame_vec3{-unit[0], -unit[1], -unit[2]} : unit;
}

sky_uniform pack_sky(const khaoz_render_frame_view& view, const matrix& projection,
                     const khaoz_render_environment_settings& environment, bool atmosphere) noexcept {
    sky_uniform result{};
    result.horizon = with_w(xyz(environment.sky_horizon), static_cast<float>(atmosphere));
    result.zenith = with_w(xyz(environment.sky_zenith));
    result.resolution = pack_resolution(view);
    const bool perspective = is_perspective(projection);
    if (perspective && has_flag(environment, KHAOZ_RENDER_ENVIRONMENT_WORLD_HORIZON) &&
        !(std::abs(projection[0]) < 1e-8F || std::abs(projection[5]) < 1e-8F)) {
        result.ground = with_w(xyz(environment.sky_ground), positive_or_zero(environment.horizon_softness));
        result.horizon_ray = pack_ray(projection);
        result.horizon_up = {view.view[4], view.view[5], view.view[6], 1.0F};
    }
    if (atmosphere && !perspective)
        return result;

    const auto discs = std::span{environment.discs}.first(std::min(environment.disc_count, KHAOZ_RENDER_MAX_SKY_DISCS));
    std::size_t count = 0;
    for (std::size_t i = 0; i < discs.size(); ++i) {
        const auto& disc = discs[i];
        const bool primary = i == 0 && has_flag(environment, KHAOZ_RENDER_ENVIRONMENT_PRIMARY_DISC);
        const auto direction = disc_direction(
            xyz(disc.direction), primary && has_flag(environment, KHAOZ_RENDER_ENVIRONMENT_OPPOSITE_PRIMARY));
        if (atmosphere) {
            result.disc_direction[count] = with_w(direction, disc.radius);
            result.disc_halo[count][1] = static_cast<float>(primary);
        } else {
            frame_vec4 place{0.0F, 0.0F, disc.radius, disc.halo_strength};
            if (!project_disc(view, projection, direction, environment, place))
                continue;
            result.disc_place[count] = place;
            result.disc_halo[count][0] = disc.halo_falloff;
        }
        result.disc_color[count++] = vec4(disc.color);
    }
    result.resolution[3] = static_cast<float>(count);
    return result;
}

} // namespace

void environment_images::pack(const khaoz_render_frame_view& view, const khaoz_render_environment_settings& environment,
                              khaoz_render_post_settings& post) noexcept {
    has_atmosphere = post.background == KHAOZ_RENDER_BACKGROUND_ATMOSPHERE &&
                     has_flag(environment, KHAOZ_RENDER_ENVIRONMENT_ATMOSPHERE);
    has_sky = (post.background == KHAOZ_RENDER_BACKGROUND_SKY || has_atmosphere) &&
              has_flag(environment, KHAOZ_RENDER_ENVIRONMENT_SKY);
    const auto projection = jittered_projection(view);
    sky = has_sky ? pack_sky(view, projection, environment, has_atmosphere) : sky_uniform{};
    atmosphere = has_atmosphere ? pack_atmosphere(view, projection, environment, post) : atmosphere_uniform{};
    if (has_atmosphere) {
        const auto& sample = environment.sample;
        std::ranges::copy(sample.key_color, std::begin(post.key_color));
        std::ranges::copy(sample.ambient_color, std::begin(post.ambient_color));
        std::ranges::copy(sample.fill_color, std::begin(post.fill_color));
        std::ranges::copy(sample.irradiance_rgb, irradiance.begin());
    } else {
        irradiance = {};
    }
}

bool environment_images::image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept {
    switch (kind) {
    case KHAOZ_RENDER_IMAGE_SKY:
        if (has_sky)
            bytes = std::as_bytes(std::span{&sky, 1});
        return true;
    case KHAOZ_RENDER_IMAGE_ATMOSPHERE:
        if (has_atmosphere)
            bytes = std::as_bytes(std::span{&atmosphere, 1});
        return true;
    case KHAOZ_RENDER_IMAGE_ATMOSPHERE_IRRADIANCE:
        if (has_atmosphere)
            bytes = std::as_bytes(std::span{irradiance});
        return true;
    default:
        return false;
    }
}

} // namespace khaoz::render
