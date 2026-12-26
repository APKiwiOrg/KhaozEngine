#include "frame_feature_admission.hpp"

#include "directional_shadow_pass.hpp"
#include "frame_packet.hpp"
#include "point_shadow_geometry.hpp"

#include <algorithm>
#include <array>
#include <bit>

namespace khaoz::render {

namespace {

bool has_point_lights(const prepared_frame& frame) noexcept { return !frame.images.point_lights.records.empty(); }

template <uint32_t Flags> bool has_post_flags(const prepared_frame& frame) noexcept {
    return (frame.post.flags & Flags) == Flags;
}

bool directional_indirect(const prepared_frame& frame) noexcept {
    return frame.post.indirect_mode == KHAOZ_RENDER_INDIRECT_DIRECTIONAL;
}

template <decal_stage Stage> bool has_decals(const prepared_frame& frame) noexcept {
    return !frame.images.decals.batch(Stage).instances.empty();
}

template <decal_stage Stage> bool draws_decals(const prepared_frame& frame) noexcept {
    return has_decals<Stage>(frame) && frame.images.decals.supported;
}

bool has_silhouettes(const prepared_frame& frame) noexcept { return !frame.images.silhouettes.meshes.empty(); }

bool requests_ambient_occlusion(const prepared_frame& frame) noexcept {
    return frame.images.ambient_occlusion.requested;
}

bool draws_ambient_occlusion(const prepared_frame& frame) noexcept {
    return frame.images.ambient_occlusion.valid && (frame.post.flags & KHAOZ_RENDER_POST_HDR) != 0 &&
           frame.quality.sample_count <= 1;
}

bool requests_grade(const prepared_frame& frame) noexcept { return requests_color_grade(frame.post); }

bool requests_fxaa(const prepared_frame& frame) noexcept {
    return (frame.quality.flags & KHAOZ_RENDER_QUALITY_FXAA) != 0;
}

// A later view of a resolving frame draws like a view without the resolve.
bool resolves_natively(const prepared_frame& frame) noexcept {
    const auto& request = frame.temporal_resolve;
    return !frame.temporal.resolve() ||
           (frame.temporal.primary.settings.history_detail <= KHAOZ_RENDER_HISTORY_FINE &&
            (request.entry == KHAOZ_RENDER_TEMPORAL_ENTRY_FUSED || request.entry == KHAOZ_RENDER_TEMPORAL_ENTRY_SPLIT));
}

// The Fine resolve writes the history pair and four children, the split entry four images and the previous depth.
uint32_t resolve_attachments(const prepared_frame& frame) noexcept {
    if (!frame.temporal.resolve())
        return 0;
    if (frame.temporal.primary.settings.history_detail == KHAOZ_RENDER_HISTORY_FINE)
        return 6;
    return frame.temporal_resolve.entry == KHAOZ_RENDER_TEMPORAL_ENTRY_SPLIT ? 5 : 0;
}

bool has_display_billboards(const prepared_frame& frame) noexcept { return !frame.images.billboards.vertices.empty(); }

bool has_beams(const prepared_frame& frame) noexcept { return frame.images.beams.queued; }

bool has_trails(const prepared_frame& frame) noexcept { return !frame.images.trails.vertices.empty(); }

bool has_textured_billboards(const prepared_frame& frame) noexcept {
    return !frame.images.textured_billboards.runs.empty();
}

bool has_overlay_meshes(const prepared_frame& frame) noexcept { return !frame.images.overlays.slots.empty(); }

constexpr std::array frame_feature_rules{
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_TEMPORAL,
                       .implied_by =
                           [](const prepared_frame& frame) noexcept {
                               return frame.temporal.active() || frame.temporal.primary.resolves ||
                                      (frame.quality.flags & KHAOZ_RENDER_QUALITY_MOTION_VISIBILITY) != 0;
                           },
                       .producer = "model.rigid-motion",
                       .available_for =
                           [](const prepared_frame& frame) noexcept {
                               return frame.temporal.active() && frame.quality.sample_count <= 1 &&
                                      resolves_natively(frame);
                           }},
    frame_feature_rule{
        .feature = KHAOZ_RENDER_FEATURE_DEBUG_VIEW,
        .implied_by =
            [](const prepared_frame& frame) noexcept { return frame.temporal.primary.diagnostics.debug_mode != 0; },
        .producer = "post.motionVectorsView, temporal.debug and temporal.detail-debug",
        .available_for =
            [](const prepared_frame& frame) noexcept {
                const auto mode = frame.temporal.primary.diagnostics.debug_mode;
                return mode == KHAOZ_RENDER_DEBUG_MOTION_VECTORS
                           ? frame.temporal.active()
                           : frame.temporal.primary.resolves && mode > KHAOZ_RENDER_DEBUG_MOTION_VECTORS &&
                                 mode <= KHAOZ_RENDER_DEBUG_SHIMMER;
            }},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_AMBIENT_OCCLUSION,
                       .implied_by = requests_ambient_occlusion,
                       .producer = "ao.horizon and ao.composite",
                       .available_for = draws_ambient_occlusion},
    frame_feature_rule{
        .feature = KHAOZ_RENDER_FEATURE_DISTORTION,
        .implied_by = [](const prepared_frame& frame) noexcept { return !frame.images.distortion.instances.empty(); },
        .producer = "effects.distortion and post.distortionApply",
        .available_for =
            [](const prepared_frame& frame) noexcept {
                const auto& field = frame.images.distortion;
                return !field.instances.empty() && (field.divisor == 2 || field.divisor == 4);
            }},
    frame_feature_rule{
        .feature = KHAOZ_RENDER_FEATURE_TRANSITION,
        .implied_by = [](const prepared_frame& frame) noexcept { return frame.images.transition.active; },
        .producer = "post.transitionSolid and post.transitionCrossfade",
        .available_for = [](const prepared_frame& frame) noexcept { return frame.images.transition.supported; }},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_POINT_LIGHTS,
                       .implied_by = has_point_lights,
                       .producer = "Point light records and clusters",
                       .available_for = has_point_lights},
    frame_feature_rule{
        .feature = KHAOZ_RENDER_FEATURE_POINT_SHADOWS,
        .implied_by = [](const prepared_frame& frame) noexcept { return !frame.images.point_lights.requests.empty(); },
        .producer = "Point shadow atlases and rigid faces",
        .available_for =
            [](const prepared_frame& frame) noexcept {
                const auto& requests = frame.images.point_lights.requests;
                return !requests.empty() && valid_point_shadow_settings(frame.point_shadow) &&
                       std::ranges::all_of(requests, [](const auto& source) {
                           return source.light.shadow_mode == KHAOZ_RENDER_POINT_SHADOW_STATIC ||
                                  source.light.shadow_mode == KHAOZ_RENDER_POINT_SHADOW_DYNAMIC;
                       });
            }},
    frame_feature_rule{
        .feature = KHAOZ_RENDER_FEATURE_KEY_SHADOW_MAP,
        .implied_by =
            [](const prepared_frame& frame) noexcept { return frame.shadow.effective_mode == KHAOZ_RENDER_SHADOW_MAP; },
        .producer = "shadow.directional",
        .available_for =
            [](const prepared_frame& frame) noexcept {
                return has_directional_shadow(frame.shadow) && frame.shadow_capture.count <= KHAOZ_RENDER_MAX_CASCADES;
            }},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_BLOB_SHADOWS,
                       .implied_by = has_decals<decal_stage::blob_shadows>,
                       .producer = "decal.ground over receivers",
                       .available_for = draws_decals<decal_stage::blob_shadows>},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_GROUND_DECALS,
                       .implied_by = has_decals<decal_stage::ground_decals>,
                       .producer = "decal.ground",
                       .available_for = draws_decals<decal_stage::ground_decals>},
    frame_feature_rule{
        .feature = KHAOZ_RENDER_FEATURE_WATER,
        .implied_by = [](const prepared_frame& frame) noexcept { return frame.images.water.queued; },
        .producer = "water.surface",
        .available_for = [](const prepared_frame& frame) noexcept { return frame.images.water.supported; }},
    frame_feature_rule{
        .feature = KHAOZ_RENDER_FEATURE_DEPTH_LINES,
        .implied_by = [](const prepared_frame& frame) noexcept { return !frame.images.depth_lines.empty(); },
        .producer = "effects.line"},
    frame_feature_rule{
        .feature = KHAOZ_RENDER_FEATURE_DISPLAY_FILLS,
        .implied_by = [](const prepared_frame& frame) noexcept { return !frame.images.display_fills.empty(); },
        .producer = "effects.line"},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_DISPLAY_BILLBOARDS,
                       .implied_by = has_display_billboards,
                       .producer = "effects.billboard",
                       .available_for = has_display_billboards},
    frame_feature_rule{
        .feature = KHAOZ_RENDER_FEATURE_PARTICLES,
        .implied_by = [](const prepared_frame& frame) noexcept { return !frame.images.particles.instances.empty(); },
        .producer = "effects.particle",
        .available_for = [](const prepared_frame& frame) noexcept {
            return !frame.images.particles.instances.empty() && frame.images.particles.procedural;
        }},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_TEXTURED_BILLBOARDS,
                       .implied_by = has_textured_billboards,
                       .producer = "effects.textured-billboard and effects.textured-billboard-motion",
                       .available_for = has_textured_billboards},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_BEAMS,
                       .implied_by = has_beams,
                       .producer = "effects.beam and effects.beam-motion",
                       .available_for = has_beams},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_TRAILS,
                       .implied_by = has_trails,
                       .producer = "effects.trail and effects.trail-motion",
                       .available_for = has_trails},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_OVERLAY_MESHES,
                       .implied_by = has_overlay_meshes,
                       .producer = "effects.overlay-mesh and effects.overlay-mesh-motion",
                       .available_for = has_overlay_meshes},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_SILHOUETTES,
                       .implied_by = has_silhouettes,
                       .producer = "outline.silhouette and outline.silhouette-motion",
                       .available_for = has_silhouettes},
    frame_feature_rule{
        .feature = KHAOZ_RENDER_FEATURE_TARGET_OUTLINES,
        .implied_by = [](const prepared_frame& frame) noexcept { return frame.images.outlines.queued; },
        .producer = "The outline mask programs and outline.composite",
        .available_for = [](const prepared_frame& frame) noexcept { return frame.images.outlines.supported; }},
    frame_feature_rule{
        .feature = KHAOZ_RENDER_FEATURE_SKY,
        .implied_by =
            [](const prepared_frame& frame) noexcept { return frame.post.background == KHAOZ_RENDER_BACKGROUND_SKY; },
        .producer = "sky.background",
        .available_for = [](const prepared_frame& frame) noexcept { return frame.images.environment.has_sky; }},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_ATMOSPHERE,
                       .implied_by =
                           [](const prepared_frame& frame) noexcept {
                               return frame.post.background == KHAOZ_RENDER_BACKGROUND_ATMOSPHERE;
                           },
                       .producer = "sky.transmittance, sky.multi-scattering and sky.sky-view",
                       .available_for =
                           [](const prepared_frame& frame) noexcept {
                               return frame.images.environment.has_atmosphere && frame.images.environment.has_sky;
                           }},
    frame_feature_rule{
        .feature = KHAOZ_RENDER_FEATURE_LDR,
        .implied_by =
            [](const prepared_frame& frame) noexcept { return (frame.post.flags & KHAOZ_RENDER_POST_HDR) == 0; },
        .producer = "LDR targets and post route"},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_BLOOM,
                       .implied_by = has_post_flags<KHAOZ_RENDER_POST_BLOOM>,
                       .producer = "post.bloomComposite",
                       .available_for = has_post_flags<KHAOZ_RENDER_POST_BLOOM>},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_COLOR_GRADE,
                       .implied_by = requests_grade,
                       .producer = "post.tonemap/grade",
                       .available_for = requests_grade},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_QUANTIZATION,
                       .implied_by = has_post_flags<KHAOZ_RENDER_POST_QUANTIZE>,
                       .producer = "post.palette",
                       .available_for = has_post_flags<KHAOZ_RENDER_POST_QUANTIZE>},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_DITHER,
                       .implied_by = has_post_flags<KHAOZ_RENDER_POST_QUANTIZE | KHAOZ_RENDER_POST_DITHER>,
                       .producer = "post.palette",
                       .available_for = has_post_flags<KHAOZ_RENDER_POST_QUANTIZE | KHAOZ_RENDER_POST_DITHER>},
    frame_feature_rule{
        .feature = KHAOZ_RENDER_FEATURE_SKINNING,
        .implied_by = [](const prepared_frame& frame) noexcept { return frame.images.skins.live_count != 0; },
        .producer = "The skinned programs, or the rigid ones over a CPU deform",
        .available_for = [](const prepared_frame& frame) noexcept { return frame.images.skins.live_count != 0; }},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_SPLAT, .producer = "ground.splat"},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_TERRAIN,
                       .producer = "ground.splat and the terrain rule of both shadow maps"},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_TILE_GROUND,
                       .producer = "ground.tile, ground.relief and ground.relief-hex"},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_FOLIAGE,
                       .implied_by = [](const prepared_frame& frame) noexcept { return frame.images.foliage.queued; },
                       .producer = "The plain and the prepared foliage programs of colour, the cascades and the lamps"},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_PROGRESSIVE_UPLOAD,
                       .producer = "The staged assets, which draw as loaded ones once they are published"},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_MATERIAL_MAPS,
                       .producer = "model.rigid and model.skinned material bindings",
                       .available_for =
                           [](const prepared_frame& frame) noexcept {
                               return !frame.images.rigid.materials.empty() || frame.images.skins.live_count != 0;
                           }},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_INTERIOR_CUT,
                       .producer =
                           "The dissolving programs of both shadow maps, model.rigid and the highlight programs"},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_DISSOLVE,
                       .producer =
                           "model.rigid, model.skinned-dissolve and the dissolving programs of both shadow maps"},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_DIRECTIONAL_INDIRECT,
                       .implied_by = directional_indirect,
                       .producer = "model.rigid indirect irradiance",
                       .available_for = directional_indirect},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_FXAA,
                       .implied_by = requests_fxaa,
                       .producer = "post.fxaa",
                       .available_for = requests_fxaa},
    frame_feature_rule{
        .feature = KHAOZ_RENDER_FEATURE_MSAA,
        .implied_by = [](const prepared_frame& frame) noexcept { return frame.quality.sample_count > 1; },
        .producer = "Multisampled scene targets and resolves"},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_SUPERSAMPLING,
                       .implied_by =
                           [](const prepared_frame& frame) noexcept {
                               return frame.quality.render_scale == KHAOZ_RENDER_SCALE_MATCH_VIEWPORT &&
                                      (frame.view.internal_width > frame.view.display_width ||
                                       frame.view.internal_height > frame.view.display_height);
                           },
                       .producer = "Frame-view internal size and final blit"},
    frame_feature_rule{.feature = KHAOZ_RENDER_FEATURE_MIP_DOWNSAMPLE,
                       .implied_by =
                           [](const prepared_frame& frame) noexcept {
                               return (frame.quality.flags & KHAOZ_RENDER_QUALITY_MIP_DOWNSAMPLE) != 0;
                           },
                       .producer = "Final-source mip generation"},
};

} // namespace

uint32_t first_unported_feature(const prepared_frame& frame, std::span<const frame_feature_rule> rules) noexcept {
    uint64_t required = frame.required_features;
    uint64_t supported = 0;
    for (const auto& rule : rules) {
        const auto bit = UINT64_C(1) << (static_cast<uint32_t>(rule.feature) - 1U);
        if (rule.implied_by != nullptr && rule.implied_by(frame))
            required |= bit;
        if (!rule.producer.empty() && (rule.available_for == nullptr || rule.available_for(frame)))
            supported |= bit;
    }
    const auto unsupported = required & ~supported;
    return unsupported == 0 ? 0 : static_cast<uint32_t>(std::countr_zero(unsupported) + 1);
}

uint32_t prepared_frame::first_unported_feature(uint32_t max_color_attachments) const noexcept {
    constexpr uint32_t resolve_feature = KHAOZ_RENDER_FEATURE_TEMPORAL;
    const auto feature = render::first_unported_feature(*this, frame_feature_rules);
    if (max_color_attachments >= resolve_attachments(*this))
        return feature;
    return feature == 0 ? resolve_feature : std::min(feature, resolve_feature);
}

} // namespace khaoz::render
