#include "frame_packet.hpp"
#include "asset_checks.hpp"
#include "buffer_limits.hpp"
#include "effect_rows.hpp"
#include "frame_packet_blocks.hpp"
#include "outline_rows.hpp"
#include "packet_rows.hpp"
#include "water_clipmap.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstring>
#include <limits>
#include <type_traits>
#include <utility>

static_assert(std::endian::native == std::endian::little);
static_assert(sizeof(float) == 4 && std::numeric_limits<float>::is_iec559);

#define PIN_SIZE(record, size)                                                                                         \
    static_assert(sizeof(khaoz_render_##record) == (size) && (size) % KHAOZ_RENDER_PACKET_ALIGNMENT == 0)
#define PIN_FIELD(record, field, offset) static_assert(offsetof(khaoz_render_##record, field) == (offset))

PIN_SIZE(packet_header, 16);
PIN_FIELD(packet_header, version, 0);
PIN_FIELD(packet_header, header_size, 4);
PIN_FIELD(packet_header, total_size, 8);
PIN_FIELD(packet_header, block_count, 12);

PIN_SIZE(packet_block, 24);
PIN_FIELD(packet_block, kind, 0);
PIN_FIELD(packet_block, offset, 4);
PIN_FIELD(packet_block, size, 8);
PIN_FIELD(packet_block, count, 12);
PIN_FIELD(packet_block, stride, 16);
PIN_FIELD(packet_block, revision, 20);

PIN_SIZE(frame_view, 344);
PIN_FIELD(frame_view, frame_index, 0);
PIN_FIELD(frame_view, absolute_view_projection, 8);
PIN_FIELD(frame_view, view, 72);
PIN_FIELD(frame_view, projection, 136);
PIN_FIELD(frame_view, view_projection, 200);
PIN_FIELD(frame_view, render_origin, 264);
PIN_FIELD(frame_view, jitter_pixels, 276);
PIN_FIELD(frame_view, jitter_clip, 284);
PIN_FIELD(frame_view, camera_position, 292);
PIN_FIELD(frame_view, viewport_x, 304);
PIN_FIELD(frame_view, viewport_y, 308);
PIN_FIELD(frame_view, viewport_width, 312);
PIN_FIELD(frame_view, viewport_height, 316);
PIN_FIELD(frame_view, internal_width, 320);
PIN_FIELD(frame_view, internal_height, 324);
PIN_FIELD(frame_view, display_width, 328);
PIN_FIELD(frame_view, display_height, 332);
PIN_FIELD(frame_view, camera_cut, 336);
PIN_FIELD(frame_view, effect_time_seconds, 340);

PIN_SIZE(rigid_instance, 176);
PIN_FIELD(rigid_instance, mesh_key, 0);
PIN_FIELD(rigid_instance, motion_key, 8);
PIN_FIELD(rigid_instance, anchor_x, 16);
PIN_FIELD(rigid_instance, anchor_y, 24);
PIN_FIELD(rigid_instance, anchor_z, 32);
PIN_FIELD(rigid_instance, transform, 40);
PIN_FIELD(rigid_instance, tint, 104);
PIN_FIELD(rigid_instance, emissive, 120);
PIN_FIELD(rigid_instance, dissolve_edge_color, 136);
PIN_FIELD(rigid_instance, specular, 152);
PIN_FIELD(rigid_instance, shininess, 156);
PIN_FIELD(rigid_instance, dissolve, 160);
PIN_FIELD(rigid_instance, dissolve_edge_width, 164);
PIN_FIELD(rigid_instance, dissolve_complement, 168);
PIN_FIELD(rigid_instance, flags, 172);

PIN_SIZE(skinned_instance, 160);
PIN_FIELD(skinned_instance, mesh_key, 0);
PIN_FIELD(skinned_instance, motion_key, 8);
PIN_FIELD(skinned_instance, transform, 16);
PIN_FIELD(skinned_instance, tint, 80);
PIN_FIELD(skinned_instance, emissive, 96);
PIN_FIELD(skinned_instance, dissolve_edge_color, 112);
PIN_FIELD(skinned_instance, specular, 128);
PIN_FIELD(skinned_instance, shininess, 132);
PIN_FIELD(skinned_instance, dissolve, 136);
PIN_FIELD(skinned_instance, dissolve_edge_width, 140);
PIN_FIELD(skinned_instance, dissolve_complement, 144);
PIN_FIELD(skinned_instance, flags, 148);
PIN_FIELD(skinned_instance, first_bone, 152);
PIN_FIELD(skinned_instance, bone_count, 156);
PIN_SIZE(bone_matrix, 64);
PIN_SIZE(skinning_settings, 8);
PIN_FIELD(skinning_settings, fused_transforms, 4);

PIN_SIZE(post_settings, 216);
PIN_FIELD(post_settings, grade_strength, 148);
PIN_FIELD(post_settings, grade_look_key, 152);
PIN_FIELD(post_settings, bloom_threshold, 160);
PIN_FIELD(post_settings, bloom_knee, 164);
PIN_FIELD(post_settings, bloom_intensity, 168);
PIN_FIELD(post_settings, bloom_radius, 172);
PIN_FIELD(post_settings, bloom_weights, 176);
PIN_FIELD(post_settings, reserved, 212);
PIN_SIZE(distortion_sprite, 48);
PIN_SIZE(distortion_settings, 96);
PIN_SIZE(transition_settings, 32);
PIN_SIZE(shadow_blob, 32);
PIN_SIZE(ground_decal, 168);
PIN_FIELD(ground_decal, shape, 80);
PIN_FIELD(ground_decal, edge_thickness, 96);
PIN_SIZE(decal_settings, 72);
PIN_SIZE(ambient_occlusion, 80);
PIN_FIELD(ambient_occlusion, radius, 64);
PIN_FIELD(ambient_occlusion, strength, 68);
PIN_FIELD(ambient_occlusion, has_inverse_projection, 72);
PIN_SIZE(palette_entry, 16);
static_assert(sizeof(khaoz_render_debug_settings) == 4);
PIN_SIZE(temporal_settings, 56);
PIN_SIZE(temporal_diagnostics, 120);
PIN_FIELD(temporal_diagnostics, keyed_skinned, 112);
PIN_SIZE(temporal_resolve_settings, 32);
PIN_FIELD(temporal_resolve_settings, sharpness, 4);
PIN_FIELD(temporal_resolve_settings, mip_bias, 8);
PIN_FIELD(temporal_resolve_settings, mip_scale, 12);
PIN_FIELD(temporal_resolve_settings, camera_travel, 16);
PIN_FIELD(temporal_resolve_settings, counts_requested, 20);
PIN_FIELD(temporal_resolve_settings, internal_bloom, 24);
PIN_SIZE(temporal_resolve_diagnostics, 56);
PIN_FIELD(temporal_resolve_diagnostics, entry, 8);
PIN_FIELD(temporal_resolve_diagnostics, previous_jitter, 48);
PIN_SIZE(quality_settings, 16);
PIN_FIELD(quality_settings, render_scale, 0);
PIN_FIELD(quality_settings, pixelated, 4);
PIN_FIELD(quality_settings, sample_count, 8);
PIN_FIELD(quality_settings, flags, 12);
PIN_SIZE(shadow_settings, 400);
PIN_FIELD(shadow_settings, camera_forward, 68);
PIN_FIELD(shadow_settings, inverse_view_projection, 120);
PIN_FIELD(shadow_settings, light_rotation, 196);
PIN_FIELD(shadow_settings, cascade_split_depths, 328);
PIN_FIELD(shadow_settings, light_hold_angle, 392);
PIN_SIZE(shadow_capture, 168);
PIN_SIZE(required_features, 8);
static_assert(sizeof(khaoz_render_line_vertex) == 28);
PIN_FIELD(line_vertex, color, 12);
PIN_SIZE(point_light, 104);
PIN_FIELD(point_light, color_intensity, 16);
PIN_FIELD(point_light, anchor_x, 32);
PIN_FIELD(point_light, shadow_key, 56);
PIN_FIELD(point_light, exclusion_min, 64);
PIN_FIELD(point_light, exclusion_max, 76);
PIN_FIELD(point_light, near_radius, 88);
PIN_FIELD(point_light, flags, 92);
PIN_FIELD(point_light, shadow_mode, 96);
PIN_SIZE(point_cluster_view, 184);
PIN_FIELD(point_cluster_view, camera_forward, 64);
PIN_FIELD(point_cluster_view, has_inverse, 76);
PIN_FIELD(point_cluster_view, fused_transforms, 80);
PIN_FIELD(point_cluster_view, reserved, 84);
PIN_FIELD(point_cluster_view, perspective_log_range, 88);
PIN_FIELD(point_cluster_view, perspective_split_depths, 92);
PIN_SIZE(point_shadow_settings, 48);
PIN_FIELD(point_shadow_settings, bias, 24);
PIN_FIELD(point_shadow_settings, projection_scale, 40);
PIN_SIZE(point_shadow_layout, 32);
PIN_FIELD(point_shadow_layout, failure, 12);
PIN_FIELD(point_shadow_layout, requested_face_resolution, 16);
PIN_FIELD(point_shadow_layout, log_refusal, 28);
PIN_SIZE(point_shadow_diagnostics, 56);
PIN_FIELD(point_shadow_diagnostics, dynamic_skinned_draws, 40);
PIN_FIELD(point_shadow_diagnostics, fallback_skinned_draws, 48);
PIN_SIZE(environment_settings, 792);
PIN_FIELD(environment_settings, flags, 0);
PIN_FIELD(environment_settings, disc_count, 4);
PIN_FIELD(environment_settings, sky_horizon, 8);
PIN_FIELD(environment_settings, horizon_softness, 44);
PIN_FIELD(environment_settings, discs, 48);
PIN_FIELD(environment_settings, atmosphere, 368);
PIN_FIELD(environment_settings, sample, 492);
PIN_FIELD(atmosphere_settings, aerial_shadow_samples, 120);
PIN_SIZE(water_ocean, 32);
PIN_FIELD(water_ocean, choppiness, 8);
PIN_FIELD(water_ocean, foam_dissipation, 24);
PIN_SIZE(water_settings, 568);
PIN_FIELD(water_settings, inverse_view_projection, 8);
PIN_FIELD(water_settings, light_direction, 72);
PIN_FIELD(water_settings, sky_horizon, 88);
PIN_FIELD(water_settings, discs, 136);
PIN_FIELD(water_settings, ocean_focus, 456);
PIN_FIELD(water_settings, ocean_sector, 504);
PIN_FIELD(water_settings, clipmap_geomorph_band, 528);
PIN_FIELD(water_settings, ocean, 536);
PIN_SIZE(water_look, 320);
PIN_FIELD(water_look, wave_scale, 80);
PIN_FIELD(water_look, glint_strength, 112);
PIN_FIELD(water_look, swell_components, 164);
PIN_FIELD(water_look, ripple_components, 188);
PIN_FIELD(water_look, wave_source, 244);
PIN_FIELD(water_look, column_extinction, 248);
PIN_FIELD(water_look, column_albedo, 280);
PIN_FIELD(water_look, underwater_sunlight, 296);
PIN_FIELD(water_look, underwater_caustics, 304);
PIN_FIELD(water_look, surf_breaker_index, 312);
PIN_SIZE(water_plane, 48);
PIN_FIELD(water_plane, half_extents, 12);
PIN_FIELD(water_plane, look, 20);
PIN_FIELD(water_plane, focus_axes, 24);
PIN_FIELD(water_plane, clipmap_levels, 28);
PIN_FIELD(water_plane, optics, 32);
PIN_FIELD(water_plane, floor_y, 36);
PIN_SIZE(water_surface, 144);
PIN_FIELD(water_surface, local_to_render, 8);
PIN_FIELD(water_surface, render_to_local, 72);
PIN_FIELD(water_surface, surface_y, 136);
PIN_FIELD(water_surface, look, 140);
PIN_SIZE(water_focus_axes, 776);
PIN_FIELD(water_focus_axes, z, 388);
PIN_SIZE(water_bathymetry, 24);
PIN_FIELD(water_bathymetry, half_extents, 16);
PIN_SIZE(water_optics, 32);
PIN_FIELD(water_optics, origin, 8);
PIN_FIELD(water_optics, size, 20);
PIN_SIZE(water_caustic_view, 72);
PIN_FIELD(water_caustic_view, has_inverse, 64);

PIN_SIZE(interior_cut, 32);
PIN_FIELD(interior_cut, window_min, 8);
PIN_FIELD(interior_cut, inverse_cell_size, 16);
PIN_FIELD(interior_cut, base_height, 20);
PIN_FIELD(interior_cut, inverse_height_step, 24);

PIN_SIZE(foliage_uniforms, 288);
PIN_FIELD(foliage_uniforms, fade_wind, 32);
PIN_FIELD(foliage_uniforms, interactors, 64);
PIN_FIELD(foliage_uniforms, wind_fade, 144);
PIN_FIELD(foliage_uniforms, previous_focus, 176);
PIN_FIELD(foliage_uniforms, previous_interactors, 192);
PIN_FIELD(foliage_uniforms, previous_agitation, 272);

PIN_SIZE(foliage_draw, 56);
PIN_FIELD(foliage_draw, patch, 8);
PIN_FIELD(foliage_draw, uniform_slot, 16);
PIN_FIELD(foliage_draw, bounds_min, 24);
PIN_FIELD(foliage_draw, cull_radius, 48);

PIN_SIZE(textured_billboard, 64);
PIN_FIELD(textured_billboard, source_uv, 16);
PIN_FIELD(textured_billboard, texture_key, 48);
PIN_SIZE(textured_billboard_run, 16);

PIN_SIZE(effect_settings, 160);
PIN_FIELD(effect_settings, particle_right, 48);
PIN_FIELD(effect_settings, particle_inverse_raster, 80);
PIN_FIELD(effect_settings, particle_soft_fade, 144);
PIN_SIZE(particle, 112);
PIN_FIELD(particle, atlas_key, 80);
PIN_FIELD(particle, flags, 104);
PIN_SIZE(particle_run, 16);

PIN_SIZE(overlay_mesh, 72);
PIN_FIELD(overlay_mesh, world, 8);

PIN_SIZE(silhouette, 96);
PIN_FIELD(silhouette, transform, 8);
PIN_FIELD(silhouette, color, 72);
PIN_FIELD(silhouette, width, 88);
PIN_FIELD(silhouette, flags, 92);

PIN_SIZE(outline_group, 40);
PIN_FIELD(outline_group, width, 16);
PIN_FIELD(outline_group, internal_to_display_log2, 32);

PIN_SIZE(outline_part, 120);
PIN_FIELD(outline_part, anchor_x, 8);
PIN_FIELD(outline_part, transform, 32);
PIN_FIELD(outline_part, dissolve, 96);
PIN_FIELD(outline_part, kind, 104);
PIN_FIELD(outline_part, flags, 108);
PIN_FIELD(outline_part, first_bone, 112);
PIN_FIELD(outline_part, bone_count, 116);

PIN_SIZE(prepare_results, 24);
PIN_FIELD(prepare_results, packet_digest, 0);
PIN_FIELD(prepare_results, block_count, 8);
PIN_FIELD(prepare_results, rigid_instance_count, 12);
PIN_FIELD(prepare_results, drawn_skinned_count, 16);
PIN_FIELD(prepare_results, culled_skinned_count, 20);

PIN_SIZE(pass_timings, 32);
PIN_FIELD(pass_timings, shadow_depth_ns, 0);
PIN_FIELD(pass_timings, model_ns, 8);
PIN_FIELD(pass_timings, transparents_ns, 16);
PIN_FIELD(pass_timings, post_ns, 24);
PIN_SIZE(record_results, 96);
PIN_FIELD(record_results, recorded_pass_count, 0);
PIN_FIELD(record_results, recorded_draw_count, 4);
PIN_FIELD(record_results, scene_draw_count, 8);
PIN_FIELD(record_results, drawn_rigid_instance_count, 12);
PIN_FIELD(record_results, visible_rigid_instance_count, 16);
PIN_FIELD(record_results, culled_rigid_instance_count, 20);
PIN_FIELD(record_results, shadow_only_rigid_instance_count, 24);
PIN_FIELD(record_results, rigid_instance_upload_bytes, 28);
PIN_FIELD(record_results, rigid_triangle_count, 32);
PIN_FIELD(record_results, skinned_triangle_count, 40);
PIN_FIELD(record_results, drawn_skinned_instance_count, 48);
PIN_FIELD(record_results, skinned_upload_bytes, 52);
PIN_FIELD(record_results, skinned_stream_upload_bytes, 56);
PIN_FIELD(record_results, pass_timings, 64);

PIN_SIZE(refusal, 56);
PIN_FIELD(refusal, reason, 0);
PIN_FIELD(refusal, descriptor_value, 4);
PIN_FIELD(refusal, device, 8);
PIN_FIELD(refusal, renderer, 16);
PIN_FIELD(refusal, block_index, 24);
PIN_FIELD(refusal, block_kind, 28);
PIN_FIELD(refusal, expected, 32);
PIN_FIELD(refusal, actual, 40);
PIN_FIELD(refusal, feature, 48);
PIN_FIELD(refusal, reserved, 52);

#undef PIN_FIELD
#undef PIN_SIZE

namespace khaoz::render {

namespace {

constexpr uint32_t no_block = KHAOZ_RENDER_PACKET_NO_BLOCK;
constexpr uint32_t alignment = KHAOZ_RENDER_PACKET_ALIGNMENT;
constexpr uint64_t header_bytes = sizeof(khaoz_render_packet_header);
constexpr uint64_t block_bytes = sizeof(khaoz_render_packet_block);

struct block_range {
    uint32_t index{no_block};
    khaoz_render_packet_block block{};

    uint64_t end() const noexcept { return uint64_t{block.offset} + block.size; }

    bool overlaps(const block_range& other) const noexcept {
        return block.size != 0 && other.block.size != 0 && block.offset < other.end() && other.block.offset < end();
    }
};

struct packet_expectation {
    khaoz_render_reason reason{};
    uint64_t expected{};
    uint64_t actual{};
    uint32_t index{no_block};
    uint32_t kind{};
};

bool invalid(khaoz_render_refusal& refusal, const packet_expectation& details) noexcept {
    refusal.reason = details.reason;
    refusal.block_index = details.index;
    refusal.block_kind = details.kind;
    refusal.expected = details.expected;
    refusal.actual = details.actual;
    return false;
}

struct packet_bounds {
    uint64_t table_end;
    uint32_t size;
};

using block_ranges = std::array<block_range, frame_packet_blocks.size()>;

bool validate_block(const block_range& candidate, const packet_bounds& bounds, std::size_t slot,
                    const block_ranges& ranges, khaoz_render_refusal& refusal) noexcept {
    const auto& block = candidate.block;
    auto fail = [&](packet_expectation details) {
        details.index = candidate.index;
        details.kind = block.kind;
        return invalid(refusal, details);
    };

    const auto& shape = frame_packet_blocks[slot];
    const auto& range = ranges[slot];
    if (range.index != no_block)
        return fail(
            {.reason = KHAOZ_RENDER_REASON_BLOCK_DUPLICATE, .expected = range.index, .actual = candidate.index});
    if (block.stride != shape.stride)
        return fail({.reason = KHAOZ_RENDER_REASON_BLOCK_STRIDE, .expected = shape.stride, .actual = block.stride});
    const auto payload_bytes = uint64_t{block.count} * block.stride;
    if (block.size != payload_bytes)
        return fail({.reason = KHAOZ_RENDER_REASON_BLOCK_SIZE, .expected = payload_bytes, .actual = block.size});
    const auto bounded_count = std::clamp(block.count, shape.min_count, shape.max_count);
    const auto expected_count = bounded_count - bounded_count % shape.count_multiple;
    if (block.count != expected_count)
        return fail({.reason = KHAOZ_RENDER_REASON_BLOCK_COUNT, .expected = expected_count, .actual = block.count});
    if (block.offset % shape.alignment != 0)
        return fail(
            {.reason = KHAOZ_RENDER_REASON_BLOCK_ALIGNMENT, .expected = shape.alignment, .actual = block.offset});
    if (block.offset < bounds.table_end)
        return fail({.reason = KHAOZ_RENDER_REASON_BLOCK_BOUNDS, .expected = bounds.table_end, .actual = block.offset});
    if (candidate.end() > bounds.size)
        return fail({.reason = KHAOZ_RENDER_REASON_BLOCK_BOUNDS, .expected = bounds.size, .actual = candidate.end()});
    for (const auto& previous : ranges) {
        if (candidate.overlaps(previous))
            return fail(
                {.reason = KHAOZ_RENDER_REASON_BLOCK_OVERLAP, .expected = previous.index, .actual = candidate.index});
    }
    return true;
}

bool validate_environment(const khaoz_render_environment_settings& environment, uint32_t index,
                          khaoz_render_refusal& refusal) noexcept {
    if (environment.disc_count > KHAOZ_RENDER_MAX_SKY_DISCS)
        return invalid(refusal, {.reason = KHAOZ_RENDER_REASON_ENVIRONMENT_DISC_COUNT,
                                 .expected = KHAOZ_RENDER_MAX_SKY_DISCS,
                                 .actual = environment.disc_count,
                                 .index = index,
                                 .kind = KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS});
    if ((environment.flags & KHAOZ_RENDER_ENVIRONMENT_ATMOSPHERE) != 0 &&
        environment.atmosphere.aerial_shadow_samples > KHAOZ_RENDER_MAX_FOG_SHADOW_SAMPLES)
        return invalid(refusal, {.reason = KHAOZ_RENDER_REASON_ENVIRONMENT_FOG_TAP_COUNT,
                                 .expected = KHAOZ_RENDER_MAX_FOG_SHADOW_SAMPLES,
                                 .actual = environment.atmosphere.aerial_shadow_samples,
                                 .index = index,
                                 .kind = KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS});
    return true;
}

uint32_t table_index(const block_ranges& ranges, khaoz_render_block_kind kind) noexcept {
    const auto row = std::ranges::find(frame_packet_blocks, kind, &frame_packet_block::kind);
    return ranges[static_cast<std::size_t>(row - frame_packet_blocks.begin())].index;
}

bool validate_skins(const frame_packet& frame, const block_ranges& ranges, skinned_mesh_lookup meshes,
                    khaoz_render_refusal& refusal) noexcept {
    const bool on_cpu = frame.skinning.cpu_skinning != 0;
    const auto valid = [&](khaoz_render_block_kind kind, const skin_rows& skins, skinned_mesh_lookup lookup) {
        const auto failure =
            check_skinned_rows(skins.rows, skins.bones.size() / sizeof(khaoz_render_bone_matrix), lookup, on_cpu);
        if (!failure)
            return true;
        refusal.descriptor_value = failure->row;
        return invalid(refusal, {.reason = failure->reason,
                                 .expected = failure->expected,
                                 .actual = failure->actual,
                                 .index = table_index(ranges, kind),
                                 .kind = static_cast<uint32_t>(kind)});
    };
    // The meshes of a replay can be gone, and nothing draws them.
    return valid(KHAOZ_RENDER_BLOCK_SKINNED_INSTANCES, {frame.skins, frame.bone_palette}, meshes) &&
           valid(KHAOZ_RENDER_BLOCK_PREVIOUS_SKINS, {frame.previous_skins, frame.previous_bones}, {});
}

bool validate_water(const frame_packet& frame, const block_ranges& ranges, khaoz_render_refusal& refusal) noexcept {
    if (frame.water.disc_count > KHAOZ_RENDER_MAX_SKY_DISCS)
        return invalid(refusal, {.reason = KHAOZ_RENDER_REASON_WATER_DISC_COUNT,
                                 .expected = KHAOZ_RENDER_MAX_SKY_DISCS,
                                 .actual = frame.water.disc_count,
                                 .index = table_index(ranges, KHAOZ_RENDER_BLOCK_WATER_SETTINGS),
                                 .kind = KHAOZ_RENDER_BLOCK_WATER_SETTINGS});
    const auto bad_planes = [&](packet_expectation details) {
        details.index = table_index(ranges, KHAOZ_RENDER_BLOCK_WATER_PLANES);
        details.kind = KHAOZ_RENDER_BLOCK_WATER_PLANES;
        return invalid(refusal, details);
    };
    const auto names_a_row = [&](uint32_t row, uint64_t count) {
        return row < count || bad_planes({.reason = KHAOZ_RENDER_REASON_WATER_ROW, .expected = count, .actual = row});
    };
    const auto looks = frame.water_looks.size() / sizeof(khaoz_render_water_look);
    const auto axes = frame.water_focus_axes.size() / sizeof(khaoz_render_water_focus_axes);
    const auto optics = frame.water_optics.size() / sizeof(khaoz_render_water_optics);
    const water_clipmap_shape shape{frame.water};
    water_clipmap_extent rings{.planes =
                                   static_cast<uint32_t>(frame.water_planes.size() / sizeof(khaoz_render_water_plane))};
    for (auto rows = frame.water_planes; !rows.empty(); rows = rows.subspan(sizeof(khaoz_render_water_plane))) {
        khaoz_render_water_plane plane{};
        std::memcpy(&plane, rows.data(), sizeof(plane));
        if (!names_a_row(plane.look, looks) ||
            (plane.focus_axes != KHAOZ_RENDER_WATER_NO_FOCUS && !names_a_row(plane.focus_axes, axes)) ||
            (plane.optics != KHAOZ_RENDER_WATER_NO_OPTICS && !names_a_row(plane.optics, optics)))
            return false;
        if (plane.clipmap_levels > KHAOZ_RENDER_WATER_CLIPMAP_MAX_LEVELS)
            return bad_planes({.reason = KHAOZ_RENDER_REASON_WATER_LEVEL_COUNT,
                               .expected = KHAOZ_RENDER_WATER_CLIPMAP_MAX_LEVELS,
                               .actual = plane.clipmap_levels});
        if (plane.clipmap_levels != 0)
            rings.hold(shape.slice(plane.clipmap_levels));
    }
    return rings.planes <= rings.most_planes() ||
           bad_planes(
               {.reason = KHAOZ_RENDER_REASON_BLOCK_COUNT, .expected = rings.most_planes(), .actual = rings.planes});
}

bool validate_water_surfaces(const frame_packet& frame, const block_ranges& ranges,
                             khaoz_render_refusal& refusal) noexcept {
    const auto bad_surfaces = [&](khaoz_render_reason reason, uint64_t expected, uint64_t actual) {
        return invalid(refusal, {.reason = reason,
                                 .expected = expected,
                                 .actual = actual,
                                 .index = table_index(ranges, KHAOZ_RENDER_BLOCK_WATER_SURFACES),
                                 .kind = KHAOZ_RENDER_BLOCK_WATER_SURFACES});
    };
    const auto looks = packet_row_count<khaoz_render_water_look>(frame.water_looks);
    const auto count = packet_row_count<khaoz_render_water_surface>(frame.water_surfaces);
    // The slots of the surfaces follow those of the planes in one buffer.
    const auto left = items_left(sizeof(water_slot), packet_row_count<khaoz_render_water_plane>(frame.water_planes));
    if (count > left)
        return bad_surfaces(KHAOZ_RENDER_REASON_BLOCK_COUNT, left, count);
    for (std::size_t index = 0; index < count; ++index) {
        const auto look = packet_row<khaoz_render_water_surface>(frame.water_surfaces, index).look;
        if (look >= looks)
            return bad_surfaces(KHAOZ_RENDER_REASON_WATER_ROW, looks, look);
    }
    return true;
}

bool validate_outlines(const frame_packet& frame, const block_ranges& ranges, skinned_mesh_lookup meshes,
                       khaoz_render_refusal& refusal) noexcept {
    const auto parts = packet_row_count<khaoz_render_outline_part>(frame.outline_parts);
    const auto groups = packet_row_count<khaoz_render_outline_group>(frame.outline_groups);
    const auto bad_group = [&](std::size_t index, khaoz_render_reason reason, uint64_t expected, uint64_t actual) {
        refusal.descriptor_value = static_cast<uint32_t>(index);
        return invalid(refusal, {.reason = reason,
                                 .expected = expected,
                                 .actual = actual,
                                 .index = table_index(ranges, KHAOZ_RENDER_BLOCK_OUTLINE_GROUPS),
                                 .kind = KHAOZ_RENDER_BLOCK_OUTLINE_GROUPS});
    };
    // Groups can share parts, and each takes slots of its own for them.
    uint64_t taken = 0;
    for (std::size_t index = 0; index < groups; ++index) {
        const auto group = packet_row<khaoz_render_outline_group>(frame.outline_groups, index);
        const auto end = uint64_t{group.first_part} + group.part_count;
        if (end > parts)
            return bad_group(index, KHAOZ_RENDER_REASON_OUTLINE_PART_RANGE, parts, end);
        const auto left = items_left(sizeof(outline_slot), taken);
        if (group.part_count > left)
            return bad_group(index, KHAOZ_RENDER_REASON_BLOCK_COUNT, left, group.part_count);
        taken += group.part_count;
    }
    if (const auto failure = check_outline_poses(
            frame.outline_parts, packet_row_count<khaoz_render_bone_matrix>(frame.outline_bones), meshes)) {
        refusal.descriptor_value = failure->part;
        return invalid(refusal, {.reason = KHAOZ_RENDER_REASON_OUTLINE_PART_BONES,
                                 .expected = failure->expected,
                                 .actual = failure->actual,
                                 .index = table_index(ranges, failure->block),
                                 .kind = static_cast<uint32_t>(failure->block)});
    }
    const auto full =
        check_outline_room({frame.outline_groups, frame.outline_parts}, meshes, frame.skinning.cpu_skinning != 0);
    return !full || bad_group(full->group, KHAOZ_RENDER_REASON_BLOCK_COUNT, full->expected, full->actual);
}

bool validate_foliage(const frame_packet& frame, const block_ranges& ranges, foliage_batch_lookup batches,
                      khaoz_render_refusal& refusal) noexcept {
    const auto slots = packet_row_count<khaoz_render_foliage_uniforms>(frame.foliage_uniforms);
    const auto valid = [&](khaoz_render_block_kind kind, std::span<const std::byte> rows) {
        const auto count = packet_row_count<khaoz_render_foliage_draw>(rows);
        for (std::size_t index = 0; index < count; ++index) {
            const auto row = packet_row<khaoz_render_foliage_draw>(rows, index);
            const auto refuse = [&](khaoz_render_reason reason, uint64_t expected, uint64_t actual) {
                refusal.descriptor_value = static_cast<uint32_t>(index);
                return invalid(refusal, {.reason = reason,
                                         .expected = expected,
                                         .actual = actual,
                                         .index = table_index(ranges, kind),
                                         .kind = static_cast<uint32_t>(kind)});
            };
            if (row.uniform_slot >= slots)
                return refuse(KHAOZ_RENDER_REASON_FOLIAGE_SLOT, slots, row.uniform_slot);
            if (row.instance_count == 0)
                return refuse(KHAOZ_RENDER_REASON_FOLIAGE_COUNT, 1, 0);
            const auto batch = batches(row.batch_key);
            if (batch.token == 0)
                continue;
            const uint32_t stands = batch.anchor == nullptr ? 0U : uint32_t{KHAOZ_RENDER_FOLIAGE_ANCHORED};
            if (const auto said = row.flags & KHAOZ_RENDER_FOLIAGE_ANCHORED; said != stands)
                return refuse(KHAOZ_RENDER_REASON_FOLIAGE_ANCHOR, stands, said);
            if (row.patch >= batch.patches.size())
                return refuse(KHAOZ_RENDER_REASON_FOLIAGE_PATCH, batch.patches.size(), row.patch);
            if (const auto held = batch.patches[row.patch].instance_count; row.instance_count > held)
                return refuse(KHAOZ_RENDER_REASON_FOLIAGE_COUNT, held, row.instance_count);
            if (kind == KHAOZ_RENDER_BLOCK_FOLIAGE_CASTERS && !casts_shadow(batch.patches[row.patch]))
                return refuse(KHAOZ_RENDER_REASON_FOLIAGE_CASTER, KHAOZ_ASSETS_FOLIAGE_CASTS_SHADOWS,
                              batch.patches[row.patch].flags);
        }
        return true;
    };
    return valid(KHAOZ_RENDER_BLOCK_FOLIAGE_DRAWS, frame.foliage_draws) &&
           valid(KHAOZ_RENDER_BLOCK_FOLIAGE_CASTERS, frame.foliage_casters);
}

uint64_t hash_bytes(uint64_t hash, std::span<const std::byte> bytes) noexcept {
    for (auto value : bytes)
        hash = (hash ^ std::to_integer<uint8_t>(value)) * UINT64_C(1099511628211);
    return hash;
}

uint64_t hash_block(uint64_t hash, khaoz_render_block_kind kind, std::span<const std::byte> bytes) noexcept {
    const std::array prefix{static_cast<uint32_t>(kind), static_cast<uint32_t>(bytes.size())};
    hash = hash_bytes(hash, std::as_bytes(std::span{prefix}));
    return hash_bytes(hash, bytes);
}

} // namespace

bool read_frame_packet(const void* packet, uint32_t size, frame_packet& frame, khaoz_render_refusal& refusal,
                       skinned_mesh_lookup skinned_meshes, foliage_batch_lookup foliage) noexcept {
    if (packet == nullptr || size < header_bytes)
        return invalid(refusal, {.reason = KHAOZ_RENDER_REASON_PACKET_BUFFER,
                                 .expected = header_bytes,
                                 .actual = packet == nullptr ? 0 : size});
    // The packet ABI checks the borrowed address modulo its alignment before reading it.
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
    if (const auto remainder = reinterpret_cast<uintptr_t>(packet) % alignment; remainder != 0)
        return invalid(refusal,
                       {.reason = KHAOZ_RENDER_REASON_PACKET_ALIGNMENT, .expected = alignment, .actual = remainder});

    khaoz_render_packet_header header{};
    std::memcpy(&header, packet, sizeof(header));
    if (header.version != KHAOZ_RENDER_PACKET_VERSION)
        return invalid(refusal, {.reason = KHAOZ_RENDER_REASON_PACKET_VERSION,
                                 .expected = KHAOZ_RENDER_PACKET_VERSION,
                                 .actual = header.version});
    if (header.header_size != header_bytes)
        return invalid(
            refusal,
            {.reason = KHAOZ_RENDER_REASON_PACKET_HEADER_SIZE, .expected = header_bytes, .actual = header.header_size});
    if (header.total_size != size)
        return invalid(
            refusal, {.reason = KHAOZ_RENDER_REASON_PACKET_TOTAL_SIZE, .expected = size, .actual = header.total_size});
    const auto table_end = header_bytes + uint64_t{header.block_count} * block_bytes;
    if (table_end > size)
        return invalid(refusal,
                       {.reason = KHAOZ_RENDER_REASON_PACKET_TABLE_BOUNDS, .expected = table_end, .actual = size});

    const auto* bytes = static_cast<const uint8_t*>(packet);
    block_ranges ranges{};
    std::array<std::size_t, frame_packet_blocks.size()> table_order{};
    for (uint32_t i = 0; i < header.block_count; ++i) {
        block_range candidate{.index = i};
        std::memcpy(&candidate.block, bytes + header_bytes + uint64_t{i} * block_bytes, sizeof(candidate.block));
        const auto kind = candidate.block.kind;
        const auto shape = std::ranges::find(frame_packet_blocks, kind,
                                             [](const auto& row) { return static_cast<uint32_t>(row.kind); });
        if (shape == frame_packet_blocks.end())
            return invalid(refusal,
                           {.reason = KHAOZ_RENDER_REASON_BLOCK_KIND, .actual = kind, .index = i, .kind = kind});
        const auto slot = static_cast<std::size_t>(shape - frame_packet_blocks.begin());
        if (!validate_block(candidate, {.table_end = table_end, .size = size}, slot, ranges, refusal))
            return false;
        ranges[slot] = candidate;
        table_order[i] = slot;
    }

    for (std::size_t slot = 0; slot < frame_packet_blocks.size(); ++slot) {
        const auto& shape = frame_packet_blocks[slot];
        if (shape.required && ranges[slot].index == no_block)
            return invalid(refusal, {.reason = KHAOZ_RENDER_REASON_BLOCK_MISSING,
                                     .expected = shape.min_count,
                                     .kind = static_cast<uint32_t>(shape.kind)});
    }

    frame = {};
    uint64_t digest = UINT64_C(14695981039346656037);
    for (auto slot : std::span{table_order}.first(header.block_count)) {
        const auto& shape = frame_packet_blocks[slot];
        const auto& block = ranges[slot].block;
        const auto payload = std::as_bytes(std::span{bytes + block.offset, block.size});
        shape.payload.read(frame, payload);
        if (shape.kind == KHAOZ_RENDER_BLOCK_ENVIRONMENT_SETTINGS &&
            !validate_environment(frame.environment, ranges[slot].index, refusal))
            return false;
        digest = hash_block(digest, shape.kind, payload);
    }
    if (!validate_skins(frame, ranges, skinned_meshes, refusal) || !validate_water(frame, ranges, refusal) ||
        !validate_water_surfaces(frame, ranges, refusal) ||
        !validate_outlines(frame, ranges, skinned_meshes, refusal) ||
        !validate_foliage(frame, ranges, foliage, refusal))
        return false;
    if (const auto failure =
            check_effect_rows(frame, table_index(ranges, KHAOZ_RENDER_BLOCK_EFFECT_SETTINGS) != no_block)) {
        refusal.descriptor_value = failure->row;
        return invalid(refusal, {.reason = failure->reason,
                                 .expected = failure->expected,
                                 .actual = failure->actual,
                                 .index = table_index(ranges, failure->block),
                                 .kind = static_cast<uint32_t>(failure->block)});
    }
    frame.results.rigid_instance_count =
        static_cast<uint32_t>(frame.rigid.size() / sizeof(khaoz_render_rigid_instance));
    frame.results.packet_digest = digest;
    frame.results.block_count = header.block_count;
    return true;
}

frame_target_key prepared_frame::target_key() const noexcept {
    const bool hdr = (post.flags & KHAOZ_RENDER_POST_HDR) != 0;
    const auto declares = [this](khaoz_render_feature feature) {
        return ((required_features >> (static_cast<uint32_t>(feature) - 1)) & 1U) != 0;
    };
    // The key holds every input that makes managed Resize replace scene color, the attachments native refuses included.
    // Ambient occlusion only adds images beside the kept scene color, so it stays out.
    const bool motion = temporal.active() || declares(KHAOZ_RENDER_FEATURE_TEMPORAL);
    const bool visibility = (quality.flags & KHAOZ_RENDER_QUALITY_MOTION_VISIBILITY) != 0;
    return {.width = static_cast<uint32_t>(view.internal_width),
            .height = static_cast<uint32_t>(view.internal_height),
            .output = {.color = hdr ? gfx::pixel_format::rgba16_float : gfx::pixel_format::rgba8_unorm,
                       .samples = std::max(1U, quality.sample_count),
                       .motion = motion,
                       .lit_visibility = (motion && visibility) || declares(KHAOZ_RENDER_FEATURE_LIT_VISIBILITY)},
            .mip_downsample = (quality.flags & KHAOZ_RENDER_QUALITY_MIP_DOWNSAMPLE) != 0,
            .bloom = temporal.primary.resolves ? temporal_resolve.internal_bloom != 0
                                               : (post.flags & KHAOZ_RENDER_POST_BLOOM) != 0};
}

void frame_packet::pack(prepared_frame& frame, khaoz_gpu_backend backend, mesh_material_lookup lookup,
                        const transition_history& previous, const temporal_latch* last, const skin_scene& scene) const {
    const auto line_count = lines.size() / sizeof(khaoz_render_line_vertex);
    frame.images.rigid.reserve(results.rigid_instance_count);
    frame.images.display_lines.reserve(line_count);

    frame.view = view;
    frame.temporal.latch(*this, frame.view, last);
    frame.images.has_motion = frame.temporal.active();
    frame.post = post;
    frame.quality = quality;
    frame.shadow = shadow;
    frame.shadow_capture = shadow_capture;
    frame.point_shadow = point_shadow;
    frame.environment = environment;
    frame.temporal_resolve = temporal_resolve;
    frame.results = results;
    frame.required_features = required_features;
    frame.newest_asset = newest_asset();
    frame.images.filters.pack(view, post, quality, palette, !distortion_sprites.empty(),
                              frame.temporal.resolve() ? &temporal_resolve : nullptr);
    frame.images.environment.pack(frame.view, environment, frame.post);
    frame.images.pack_uniforms(frame.view, frame.post, backend);
    frame.images.pack_interior_cut(interior_cut, interior_fields);
    frame.images.temporal_resolve.pack(frame.temporal, frame.view, frame.post, temporal_resolve);
    if (frame.temporal.resolve()) {
        frame.images.model[30] = temporal_resolve.mip_bias;
        frame.images.model[31] = temporal_resolve.mip_scale;
    }
    frame.images.transition.pack(frame.target_key(), transition, previous, frame.temporal.primary.resolves);
    frame.images.distortion.pack(view, post, frame.images.display_view_projection, distortion, distortion_sprites);
    frame.images.decals.pack(*this, std::span{frame.images.model}.first<16>(), frame.images.environment.has_atmosphere);
    frame.images.ambient_occlusion.pack(ambient_occlusion, view, post);
    const auto noise_phase = frame.temporal.resolve() ? view.frame_index % water_column_noise_phases : 0;
    frame.images.water.pack(*this, {.raster = std::span{frame.images.model}.first<16>(),
                                    .light_color = frame.post.key_color,
                                    .atmosphere = frame.images.environment.has_atmosphere,
                                    .column_noise = static_cast<float>(noise_phase)});
    frame.images.caustics.pack(*this);
    frame.images.silhouettes.pack(silhouettes, std::span{frame.images.model}.first<16>(), view.render_origin,
                                  frame.images.interior);
    const auto coverage_levels =
        frame_target_layout{frame.target_key()}.describe_resolved(frame_target::color).mip_levels;
    frame.images.outlines.pack(*this, frame.images.interior, frame.images.display_view_projection, coverage_levels > 1);
    frame.images.foliage.pack(*this);
    frame.images.display_fills.assign(fills.begin(), fills.end());
    frame.images.depth_lines.assign(depth_lines.begin(), depth_lines.end());
    frame.images.billboards.pack(display_billboards, effect_settings, view);
    frame.images.textured_billboards.pack(textured_billboards, effect_settings, view);
    frame.images.particles.pack(particles, effect_settings, view, post, std::span{frame.images.model}.first<16>(),
                                frame.images.environment.has_atmosphere);
    frame.images.beams.pack(beams, effect_settings, view);
    frame.images.trails.pack({.styles = trail_styles, .samples = trail_samples}, effect_settings, view);
    frame.images.overlays.pack(overlay_meshes, effect_settings, view, std::span{frame.images.model}.first<16>());
    frame.images.point_lights.pack(point_lights, point_cluster_view, view, frame.images.model,
                                   point_shadow.enabled != 0);
    frame.images.lighting.pack(*this, frame.images.caustics, frame.images.point_lights, frame.images.model);
    frame.images.rigid.pack(rigid, view, lookup,
                            shadow.effective_mode == KHAOZ_RENDER_SHADOW_MAP ||
                                !frame.images.point_lights.requests.empty(),
                            frame.temporal.active());
    frame.images.skins.pack(*this, frame.images.point_lights.requests, scene);
    frame.results.drawn_skinned_count = frame.images.skins.drawn_count;
    frame.results.culled_skinned_count = frame.images.skins.culled_count;
    frame.images.display_lines.resize(line_count);
    if (!lines.empty())
        std::memcpy(frame.images.display_lines.data(), lines.data(), lines.size());
}

void prepared_frame_storage::note_recorded(const khaoz_render_temporal_diagnostics& recorded,
                                           bool ambient_occlusion_refused) noexcept {
    if (ambient_occlusion_refused)
        live_.drop_ambient_occlusion();
    submissions_.note_recorded();
    auto& prepared = live_.temporal.primary.diagnostics;
    prepared.history_valid = recorded.history_valid;
    prepared.last_reset = recorded.last_reset;
    prepared.history_detail = recorded.history_detail;
    prepared.detail_fallback = recorded.detail_fallback;
    live_.temporal.primary.settings.history_detail = recorded.history_detail;
    auto primary = live_.temporal.primary;
    if (recorded.history_valid == 0)
        primary.previous.reset();
    last_ = primary;
    previous_ = live_.images.transition.next;
    live_.images.transition.capture = false;
}

void prepared_frame_storage::prepare(const frame_packet& packet, khaoz_gpu_backend backend, mesh_material_lookup lookup,
                                     bool grade_resolved, const skin_scene& skins) {
    const auto* last = last_ ? &*last_ : nullptr;
    packet.pack(staging_, backend, lookup, previous_, last, skins);
    staging_.without_ambient_occlusion.prepare(packet, staging_, submissions_, last);
    if (!grade_resolved)
        staging_.images.tone[3] = 0.0F;
    static_assert(std::is_nothrow_swappable_v<prepared_frame>);
    std::swap(live_, staging_);
    // Managed sizes its targets at the first sized preparation of a frame and at render for any later view.
    if (prepared_index_ != packet.view.frame_index)
        previous_ = live_.images.transition.prepared;
    prepared_index_ = packet.view.frame_index;
}

} // namespace khaoz::render
