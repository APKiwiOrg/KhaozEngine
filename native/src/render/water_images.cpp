#include "water_images.hpp"

#include "frame_packet.hpp"
#include "water_rows.hpp"
#include "water_waves.hpp"

#include <optional>

namespace khaoz::render {
namespace {

constexpr uint32_t known_parts = KHAOZ_RENDER_WATER_BOUNDED * 2U - 1U;

struct view_frustum {
    std::array<frame_vec4, 6> planes;

    explicit view_frustum(std::span<const float, 16> matrix) noexcept {
        const auto column = [&](std::size_t lane) {
            return frame_vec4{matrix[lane], matrix[lane + 4], matrix[lane + 8], matrix[lane + 12]};
        };
        const auto x = column(0);
        const auto y = column(1);
        const auto z = column(2);
        const auto w = column(3);
        for (std::size_t lane = 0; lane < 4; ++lane) {
            planes[0][lane] = w[lane] + x[lane];
            planes[1][lane] = w[lane] - x[lane];
            planes[2][lane] = w[lane] + y[lane];
            planes[3][lane] = w[lane] - y[lane];
            planes[4][lane] = z[lane];
            planes[5][lane] = w[lane] - z[lane];
        }
    }

    [[nodiscard]] bool reaches(const frame_vec3& low, const frame_vec3& high) const noexcept {
        return std::ranges::none_of(planes, [&](const auto& plane) {
            const float x = plane[0] >= 0.0F ? high[0] : low[0];
            const float y = plane[1] >= 0.0F ? high[1] : low[1];
            const float z = plane[2] >= 0.0F ? high[2] : low[2];
            return plane[0] * x + plane[1] * y + plane[2] * z + plane[3] < 0.0F;
        });
    }
};

bool swells(const khaoz_render_water_look& look) noexcept {
    return look.swell_amplitude > 0.0F && look.swell_wavelength > 0.0F;
}

bool displaces(const khaoz_render_water_look& look) noexcept { return draws_ocean(look) || swells(look); }

// The parts name each kind of body the view queues.
bool names_bodies(uint32_t parts, std::size_t planes, std::size_t surfaces) noexcept {
    const auto named = [parts](std::size_t rows, uint32_t part) { return rows == 0 || (parts & part) != 0; };
    return planes + surfaces != 0 && (parts & ~known_parts) == 0 && named(planes, KHAOZ_RENDER_WATER_PLANES) &&
           named(surfaces, KHAOZ_RENDER_WATER_BOUNDED);
}

// An ocean needs the part that brings its sea.
bool known_waves(const khaoz_render_water_look& look, uint32_t parts) noexcept {
    return look.wave_source == KHAOZ_RENDER_WATER_PROCEDURAL ||
           (draws_ocean(look) && (parts & KHAOZ_RENDER_WATER_OCEAN) != 0);
}

// A displaced plane needs exactly one grid to draw through.
bool draws_natively(const khaoz_render_water_plane& plane, const khaoz_render_water_look& look,
                    uint32_t parts) noexcept {
    const bool focused = plane.focus_axes != KHAOZ_RENDER_WATER_NO_FOCUS;
    return known_waves(look, parts) && (!displaces(look) || focused != (plane.clipmap_levels != 0));
}

water_route route_of(const khaoz_render_water_plane& plane, const khaoz_render_water_look& look) noexcept {
    if (!displaces(look))
        return water_route::quad;
    return plane.clipmap_levels != 0 ? water_route::clipmap : water_route::grid;
}

// The swell moves a point at most this far, so a culled plane has no crest in view. Nothing bounds the maps of an
// ocean.
bool may_be_visible(const khaoz_render_water_plane& plane, const khaoz_render_water_look& look,
                    const view_frustum& frustum) noexcept {
    if (draws_ocean(look))
        return true;
    constexpr float inverse_two_pi = 0.15915494F;
    const bool moves = swells(look);
    const float horizontal = moves ? std::abs(look.swell_steepness) * look.swell_wavelength * inverse_two_pi : 0.0F;
    const float vertical = moves ? look.swell_amplitude : 0.0F;
    const float x = std::abs(plane.half_extents[0]) + horizontal;
    const float z = std::abs(plane.half_extents[1]) + horizontal;
    const auto& center = plane.center;
    return frustum.reaches({center[0] - x, center[1] - vertical, center[2] - z},
                           {center[0] + x, center[1] + vertical, center[2] + z});
}

frame_vec4 lanes(const float (&values)[4]) noexcept { return {values[0], values[1], values[2], values[3]}; }

water_uniform pack_frame(const frame_packet& packet, const water_view& view) noexcept {
    const auto& water = packet.water;
    const auto& origin = packet.view.render_origin;
    water_uniform uniform{};
    std::ranges::copy(view.raster, uniform.view_projection.begin());
    std::ranges::copy(water.inverse_view_projection, uniform.inverse_view_projection.begin());
    uniform.light_direction = lanes(water.light_direction);
    std::ranges::copy(view.light_color, uniform.light_color.begin());
    for (std::size_t axis = 0; axis < 3; ++axis) {
        uniform.camera_position[axis] = packet.view.camera_position[axis] - origin[axis];
        uniform.render_origin[axis] = origin[axis];
    }
    uniform.sky_horizon = lanes(water.sky_horizon);
    uniform.sky_zenith = lanes(water.sky_zenith);
    uniform.sky_params = {static_cast<float>(water.disc_count), view.atmosphere ? 1.0F : 0.0F, 0.0F, 0.0F};
    uniform.sky_ground = lanes(water.sky_ground);
    uniform.fft_focus = lanes(water.ocean_focus);
    uniform.fft_rotation_cosine = lanes(water.ocean_rotation_cosine);
    uniform.fft_rotation_sine = lanes(water.ocean_rotation_sine);
    uniform.fft_sector = lanes(water.ocean_sector);
    for (std::size_t i = 0; i < water.disc_count; ++i) {
        const auto& disc = water.discs[i];
        uniform.disc_color[i] = lanes(disc.color);
        uniform.disc_direction[i] = {disc.direction[0], disc.direction[1], disc.direction[2], disc.radius};
        uniform.disc_halo[i] = {disc.halo_strength, disc.halo_falloff, 0.0F, 0.0F};
    }
    if (view.atmosphere && (packet.environment.flags & KHAOZ_RENDER_ENVIRONMENT_PRIMARY_DISC) != 0)
        uniform.disc_halo[0][2] = 1.0F;
    return uniform;
}

void pack_look(water_uniform& uniform, const khaoz_render_water_look& look, float time) noexcept {
    const auto unit = [](float value) { return std::clamp(value, 0.0F, 1.0F); };
    const auto waves = pack_waves(look, time);
    uniform.wave_params = waves.wave_params;
    uniform.detail_params = waves.detail_params;
    uniform.swell_params = waves.swell_params;
    uniform.swell_shape = waves.swell_shape;
    uniform.ripple_spectrum = waves.ripple_spectrum;
    uniform.footprint_params = waves.footprint_params;
    uniform.deep_color = lanes(look.deep_color);
    uniform.shallow_color = lanes(look.shallow_color);
    uniform.horizon_color = lanes(look.horizon_color);
    uniform.absorption = lanes(look.absorption);
    uniform.foam_color = lanes(look.foam_color);
    uniform.shore_glint = {look.shore_fade_distance, look.glint_strength, look.glint_exponent, look.opacity};
    uniform.reflect_glint = {look.sky_reflection_strength, look.sky_reflection_sun_strength, look.glint_roughness,
                             look.glint_distant_roughness};
    uniform.foam_params = {look.foam_strength, look.foam_crest_coverage, look.foam_shore_width,
                           look.foam_pattern_scale};
    uniform.bathymetry_params = {0.0F, unit(look.shoaling_strength), managed_max(look.shoaling_depth_scale, 1e-4F),
                                 0.0F};
    uniform.surf_params = {unit(look.surf_strength), 0.0F, managed_max(look.surf_band_width, 1e-3F),
                           look.surf_crest_bias};
    uniform.surf_shape = {managed_max(look.surf_trail_width, 0.0F), unit(look.surf_amplitude_collapse), 0.0F, 0.0F};
    uniform.column_extinction = lanes(look.column_extinction);
    uniform.column_scattering = lanes(look.column_scattering);
    uniform.column_albedo = lanes(look.column_albedo);
}

// The rectangle's corner and reciprocal size, and the world size of one texel.
struct shore_rows {
    frame_vec4 rect{};
    float texel{};
};

shore_rows pack_shore(const khaoz_render_water_bathymetry& bathymetry, uint32_t resolution) noexcept {
    const auto& center = bathymetry.center;
    const auto& half = bathymetry.half_extents;
    const std::array size{2.0F * half[0], 2.0F * half[1]};
    const auto texels = static_cast<float>(resolution);
    return {{center[0] - half[0], center[1] - half[1], 1.0F / size[0], 1.0F / size[1]},
            managed_max(size[0] / texels, size[1] / texels)};
}

void pack_ocean(water_uniform& uniform, const water_ocean_frame& ocean) noexcept {
    const auto& spectrum = ocean.spectrum;
    const auto per_cascade = [](const cascade_lanes& lane) { return frame_vec4{lane[0], lane[1], lane[2], 0.0F}; };
    uniform.fft_params = {1.0F, static_cast<float>(spectrum.cascades), static_cast<float>(spectrum.resolution),
                          ocean.mipped ? static_cast<float>(full_mip_levels(spectrum.resolution) - 1) : 0.0F};
    uniform.fft_tiles = per_cascade(spectrum.tile_metres);
    uniform.fft_variance = per_cascade(spectrum.slope_variance);
    uniform.fft_wave = per_cascade(spectrum.mean_wave_number);
    uniform.bathymetry_params[3] = spectrum.significant_height;
}

// The shallows weigh each cascade by its own mean wave number, so they act on an ocean only.
void pack_shallows(water_uniform& uniform, const khaoz_render_water_look& look, float significant_height) noexcept {
    uniform.bathymetry_params[0] = 1.0F;
    uniform.surf_params[1] = managed_max(significant_height, 0.0F) / managed_max(look.surf_breaker_index, 1e-3F);
}

// A plane's binding beside the live field it names.
struct optics_rows {
    khaoz_render_water_optics binding{};
    std::optional<water_field_facts> field;

    [[nodiscard]] bool triangles() const noexcept {
        return field && field->mode == KHAOZ_ASSETS_WATER_OPTICS_TRIANGLES;
    }
};

optics_rows read_optics(const frame_packet& packet, const khaoz_render_water_plane& plane) noexcept {
    if (plane.optics == KHAOZ_RENDER_WATER_NO_OPTICS)
        return {};
    const auto binding = read_water_row<khaoz_render_water_optics>(packet.water_optics, plane.optics);
    return {binding, packet.water_fields(KHAOZ_ASSETS_WATER_OPTICS, binding.field_key)};
}

void pack_optics(water_uniform& uniform, const optics_rows& optics, const frame_vec3& origin) noexcept {
    if (!optics.field)
        return;
    const auto& size = optics.binding.size;
    const auto corner = xyz(optics.binding.origin) - origin;
    uniform.optics_rect = {corner[0], corner[2], 1.0F / size[0], 1.0F / size[1]};
    uniform.optics_params = {corner[1], static_cast<float>(optics.field->mode), static_cast<float>(optics.field->width),
                             static_cast<float>(optics.field->height)};
}

void append_quad(std::vector<frame_vec3>& vertices, const khaoz_render_water_plane& plane) {
    const auto& center = plane.center;
    const std::array x{center[0] - plane.half_extents[0], center[0] + plane.half_extents[0]};
    const std::array z{center[2] - plane.half_extents[1], center[2] + plane.half_extents[1]};
    for (const float line : z)
        for (const float edge : x)
            vertices.push_back({edge, center[1], line});
}

void append_grid(std::vector<frame_vec3>& vertices, const khaoz_render_water_focus_axes& axes, float height) {
    vertices.reserve(vertices.size() + water_grid_vertices);
    for (const float z : axes.z)
        for (const float x : axes.x)
            vertices.push_back({x, height, z});
}

} // namespace

void water_images::pack(const frame_packet& packet, const water_view& view) {
    const auto count = packet.water_planes.size() / sizeof(khaoz_render_water_plane);
    bounded.pack(packet.water_surfaces);
    const auto surfaces = bounded.meshes.size();
    slots.assign(count + surfaces, {});
    quads.clear();
    grids.clear();
    clipmaps.clear();
    clipmap_extent = {};
    draws.clear();
    bathymetry_key = 0;
    optics_keys.clear();
    ocean = {.settings = packet.water.ocean, .mipped = (packet.water.parts & KHAOZ_RENDER_WATER_CLIPMAP) != 0};
    column_planes = 0;
    queued = !slots.empty() || packet.water.parts != 0;
    supported = names_bodies(packet.water.parts, count, surfaces);
    if (!supported)
        return;

    const view_frustum frustum{packet.view.view_projection};
    const auto frame = pack_frame(packet, view);
    shore_rows shore;
    if (const auto field = packet.water_fields(KHAOZ_ASSETS_WATER_BATHYMETRY, packet.water_bathymetry.field_key)) {
        bathymetry_key = packet.water_bathymetry.field_key;
        shore = pack_shore(packet.water_bathymetry, field->width);
    }
    if (const auto spectrum = packet.water_fields.spectrum(ocean.settings.spectrum_key))
        ocean.spectrum = *spectrum;
    const auto pack_body = [&](water_uniform& uniform, const khaoz_render_water_look& look, float surface_y) {
        uniform = frame;
        pack_look(uniform, look, packet.view.effect_time_seconds);
        uniform.bathymetry_rect = shore.rect;
        uniform.surf_shape[2] = surface_y;
        uniform.surf_shape[3] = shore.texel;
        if (draws_ocean(look)) {
            pack_ocean(uniform, ocean);
            if (bathymetry_key != 0)
                pack_shallows(uniform, look, ocean.spectrum.significant_height);
        }
        if (lights_column(look))
            uniform.column_albedo[3] = view.column_noise;
    };
    const auto note_look = [&](const khaoz_render_water_look& look) {
        ocean.wanted = ocean.wanted || draws_ocean(look);
        column_planes += lights_column(look) ? 1U : 0U;
    };
    const water_clipmap_shape shape{packet.water};
    const auto origin = xyz(packet.view.render_origin);
    const water_clipmap_viewpoint viewpoint{xyz(packet.view.camera_position) - origin, origin};
    water_clipmap_extent rings{.planes = static_cast<uint32_t>(count)};
    std::array<uint32_t, 3> slices{};
    for (std::size_t i = 0; i < count; ++i) {
        auto plane = read_water_row<khaoz_render_water_plane>(packet.water_planes, i);
        const auto look = read_water_row<khaoz_render_water_look>(packet.water_looks, plane.look);
        supported = supported && draws_natively(plane, look, packet.water.parts);
        if (!supported)
            return;
        note_look(look);
        for (std::size_t axis = 0; axis < 3; ++axis)
            plane.center[axis] -= origin.at(axis);
        const auto route = route_of(plane, look);
        if (route == water_route::clipmap)
            rings.hold(shape.slice(plane.clipmap_levels));
        const auto optics = read_optics(packet, plane);
        const auto optics_key = optics.binding.field_key;
        if (optics.field && std::ranges::find(optics_keys, optics_key) == optics_keys.end())
            optics_keys.push_back(optics_key);
        const bool lost_field = plane.optics != KHAOZ_RENDER_WATER_NO_OPTICS && !optics.field;
        if (lost_field || !may_be_visible(plane, look, frustum))
            continue;

        draws.push_back({static_cast<uint32_t>(i), route, slices.at(static_cast<std::size_t>(route))++, optics_key,
                         optics.triangles()});
        switch (route) {
        case water_route::quad:
            append_quad(quads, plane);
            break;
        case water_route::grid:
            append_grid(grids, read_water_row<khaoz_render_water_focus_axes>(packet.water_focus_axes, plane.focus_axes),
                        plane.center[1]);
            break;
        case water_route::clipmap:
            clipmaps.emplace_back(shape, plane, viewpoint);
            break;
        }
        pack_body(slots[i].uniform, look, plane.center[1]);
        pack_optics(slots[i].uniform, optics, origin);
    }
    for (std::size_t i = 0; i < surfaces; ++i) {
        const auto surface = read_water_row<khaoz_render_water_surface>(packet.water_surfaces, i);
        const auto look = read_water_row<khaoz_render_water_look>(packet.water_looks, surface.look);
        supported = supported && known_waves(look, packet.water.parts);
        note_look(look);
        pack_body(slots[count + i].uniform, look, surface.surface_y);
    }
    if (!clipmaps.empty())
        clipmap_extent = rings;
}

bool water_images::image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept {
    switch (kind) {
    case KHAOZ_RENDER_IMAGE_WATER_SLOTS:
        bytes = std::as_bytes(std::span{slots});
        return true;
    case KHAOZ_RENDER_IMAGE_WATER_QUADS:
        bytes = std::as_bytes(std::span{quads});
        return true;
    case KHAOZ_RENDER_IMAGE_WATER_GRIDS:
        bytes = std::as_bytes(std::span{grids});
        return true;
    default:
        return bounded.image(kind, bytes);
    }
}

} // namespace khaoz::render
