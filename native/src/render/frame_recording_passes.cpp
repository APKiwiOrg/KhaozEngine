#include "frame_recording.hpp"

#include "ambient_occlusion_pass.hpp"
#include "debug_vertex_pass.hpp"
#include "directional_shadow_pass.hpp"
#include "fogged_effect_pass.hpp"
#include "foliage_pass.hpp"
#include "ground_decal_pass.hpp"
#include "ground_pass.hpp"
#include "interior_cut_pass.hpp"
#include "outline_pass.hpp"
#include "overlay_mesh_pass.hpp"
#include "p1_recording_passes.hpp"
#include "p4_environment_passes.hpp"
#include "p4_output_passes.hpp"
#include "p4_post_chain.hpp"
#include "p4_screen_effects.hpp"
#include "particle_pass.hpp"
#include "point_light_pass.hpp"
#include "point_shadow_pass.hpp"
#include "silhouette_pass.hpp"
#include "skin_motion_upload.hpp"
#include "skinned_geometry_pass.hpp"
#include "temporal_count_probe.hpp"
#include "temporal_debug_view.hpp"
#include "temporal_resolve_passes.hpp"
#include "textured_billboard_pass.hpp"
#include "water_caustic_pass.hpp"
#include "water_column_copy.hpp"
#include "water_ocean_pass.hpp"
#include "water_pass.hpp"

namespace khaoz::render {
namespace {

pass_list production_passes(recording_calls& calls) {
    pass_list passes;
    auto cut = std::make_unique<interior_cut_pass>();
    const auto& interiors = *cut;
    passes.push_back(std::move(cut));
    auto snapshot = std::make_unique<transition_snapshot>();
    const auto& frozen = *snapshot;
    passes.push_back(std::move(snapshot));
    auto environment = std::make_unique<atmosphere_pass>();
    calls.atmosphere = environment.get();
    passes.push_back(std::move(environment));
    auto upload = std::make_unique<p1_frame_upload>();
    const auto& buffers = *upload;
    passes.push_back(std::move(upload));
    auto posed_upload = std::make_unique<skinned_upload>();
    auto deformed_upload = std::make_unique<deformed_skin_upload>();
    const skin_uploads skins{*posed_upload, *deformed_upload};
    passes.push_back(std::move(posed_upload));
    passes.push_back(std::move(deformed_upload));
    auto motion_upload = std::make_unique<skin_motion_upload>(buffers);
    const auto& skin_motion = *motion_upload;
    passes.push_back(std::move(motion_upload));
    auto post_upload = std::make_unique<post_uniform_upload>();
    const auto& uniforms = *post_upload;
    passes.push_back(std::move(post_upload));
    auto temporal_upload = std::make_unique<temporal_uniform_upload>();
    auto& temporal = *temporal_upload;
    passes.push_back(std::move(temporal_upload));
    auto decal_upload = std::make_unique<ground_decal_upload>();
    auto& decals = *decal_upload;
    passes.push_back(std::move(decal_upload));
    auto foliage_slots = std::make_unique<foliage_upload>();
    const auto& foliage = *foliage_slots;
    passes.push_back(std::move(foliage_slots));
    auto shadow = std::make_unique<directional_shadow_pass>(buffers, skins, interiors, foliage);
    const auto* shadows = calls.shadows = shadow.get();
    passes.push_back(std::move(shadow));
    auto point = std::make_unique<point_shadow_pass>(buffers, skins, interiors, foliage);
    auto* point_shadows = calls.point_shadows = point.get();
    passes.push_back(std::move(point));
    auto caustics = std::make_unique<water_caustic_pass>();
    calls.caustics = caustics.get();
    passes.push_back(std::move(caustics));
    passes.push_back(std::make_unique<point_light_pass>(point_shadows));
    passes.push_back(std::make_unique<p1_opaque>(buffers, shadows, point_shadows));
    passes.push_back(std::make_unique<ground_pass>(buffers));
    passes.push_back(std::make_unique<foliage_pass>(buffers, foliage));
    passes.push_back(std::make_unique<p4_scene_resolve>(scene_resolve_stage::blob_depth));
    passes.push_back(std::make_unique<ground_decal_pass>(decal_stage::blob_shadows, decals));
    passes.push_back(std::make_unique<skinned_geometry_pass>(skins.posed, skin_motion));
    passes.push_back(std::make_unique<deformed_skin_pass>(skins.deformed, skin_motion));
    auto occlusion = std::make_unique<ambient_occlusion_pass>(decals);
    calls.ambient_occlusion = occlusion.get();
    passes.push_back(std::move(occlusion));
    passes.push_back(std::make_unique<sky_background_pass>(background_stage::before_opaque_copy));
    passes.push_back(std::make_unique<p1_starfield>(background_stage::before_opaque_copy));
    passes.push_back(std::make_unique<temporal_opaque_copy>());
    passes.push_back(std::make_unique<textured_billboard_pass>());
    passes.push_back(std::make_unique<fogged_effect_pass>(effect_route::beam));
    passes.push_back(std::make_unique<fogged_effect_pass>(effect_route::trail));
    passes.push_back(std::make_unique<overlay_mesh_pass>());
    passes.push_back(std::make_unique<silhouette_pass>());
    passes.push_back(std::make_unique<p4_scene_resolve>(scene_resolve_stage::depth_normal));
    passes.push_back(std::make_unique<sky_background_pass>(background_stage::ordinary));
    passes.push_back(std::make_unique<p1_starfield>(background_stage::ordinary));
    passes.push_back(std::make_unique<ground_decal_pass>(decal_stage::ground_decals, decals));
    passes.push_back(std::make_unique<water_column_copy>());
    auto evolution = std::make_unique<water_ocean_pass>();
    const auto& ocean = *(calls.ocean = evolution.get());
    passes.push_back(std::move(evolution));
    passes.push_back(std::make_unique<water_pass>(ocean));
    passes.push_back(std::make_unique<particle_pass>());
    passes.push_back(std::make_unique<debug_vertex_pass>(debug_vertex_route::depth_lines));
    passes.push_back(std::make_unique<p4_scene_resolve>(scene_resolve_stage::color));
    passes.push_back(std::make_unique<distortion_pass>());
    passes.push_back(std::make_unique<temporal_outline_inputs>(uniforms));
    auto resolve = std::make_unique<temporal_resolve_pass>(temporal, shadows);
    const auto& resolved = *(calls.temporal_resolve = resolve.get());
    passes.push_back(std::move(resolve));
    auto probe = std::make_unique<temporal_count_probe>(resolved);
    calls.temporal_counts = probe.get();
    passes.push_back(std::move(probe));
    passes.push_back(std::make_unique<temporal_fine_update>(resolved));
    passes.push_back(std::make_unique<p4_post_chain>(uniforms));
    passes.push_back(std::make_unique<p4_downsample>());
    passes.push_back(std::make_unique<p1_blit>(buffers));
    passes.push_back(std::make_unique<motion_vectors_view>());
    passes.push_back(std::make_unique<temporal_debug_view>(resolved));
    passes.push_back(std::make_unique<outline_pass>());
    passes.push_back(std::make_unique<debug_vertex_pass>(debug_vertex_route::display_fills));
    passes.push_back(std::make_unique<p1_lines>());
    passes.push_back(std::make_unique<fogged_effect_pass>(effect_route::display_billboard));
    passes.push_back(std::make_unique<transition_overlay>(frozen));
    return passes;
}

} // namespace

frame_recording::frame_recording(const khaoz_render_renderer_desc& desc)
    : outputs_(desc), passes_(production_passes(calls_)), readers_(recorded_diagnostics_readers),
      keeps_uploads_((desc.flags & KHAOZ_RENDER_RENDERER_KEEPS_UPLOADS) != 0) {}

std::optional<recorded_lut> frame_recording::atmosphere_lut(uint32_t kind) const noexcept {
    if (diagnostics_.recorded && calls_.atmosphere != nullptr)
        return calls_.atmosphere->lookup_lut(kind);
    return std::nullopt;
}

std::optional<recorded_lut> frame_recording::cascade_atlas(uint32_t kind) const noexcept {
    if (kind == KHAOZ_RENDER_DIAGNOSTIC_CASCADE_ATLAS && calls_.shadows != nullptr)
        return calls_.shadows->rendered_atlas();
    return std::nullopt;
}

std::optional<recorded_lut> frame_recording::recorded_image(uint32_t kind) const {
    const bool caustics =
        kind == KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTIC_FIELD || kind == KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTIC_MAP;
    if (caustics && calls_.caustics != nullptr)
        return calls_.caustics->drawn_atlas(kind);
    if (kind == KHAOZ_RENDER_DIAGNOSTIC_WATER_OCEAN_MAP && calls_.ocean != nullptr)
        return calls_.ocean->recorded_map();
    frame_target target;
    switch (kind) {
    case KHAOZ_RENDER_DIAGNOSTIC_SCENE_COLOR: target = frame_target::color; break;
    case KHAOZ_RENDER_DIAGNOSTIC_SCENE_DEPTH: target = frame_target::depth; break;
    case KHAOZ_RENDER_DIAGNOSTIC_SCENE_DEPTH_COLOR: target = frame_target::depth_color; break;
    case KHAOZ_RENDER_DIAGNOSTIC_MOTION_TARGET: target = frame_target::motion; break;
    default:
        return diagnostics_.recorded ? diagnostics_.image(kind) : std::nullopt;
    }
    const auto* targets = diagnostics_.recorded ? targets_.active() : nullptr;
    if (targets == nullptr || (target == frame_target::motion && !targets->layout().key().output.motion))
        return recorded_lut{};
    return recorded_lut{targets->texture(target), targets->layout().describe_resolved(target)};
}

uint32_t frame_recording::caustic_layers() const noexcept {
    return calls_.caustics != nullptr ? calls_.caustics->layers() : 0;
}

std::optional<recorded_buffer> frame_recording::ocean_foam(uint32_t kind) const noexcept {
    if (kind == KHAOZ_RENDER_DIAGNOSTIC_WATER_OCEAN_FOAM && calls_.ocean != nullptr)
        return calls_.ocean->recorded_foam();
    return std::nullopt;
}

std::optional<temporal_count_grid> frame_recording::armed_counts(uint32_t kind) const noexcept {
    if (kind == KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL_COUNTS && calls_.temporal_counts != nullptr)
        return calls_.temporal_counts->armed();
    return std::nullopt;
}

void frame_recording::configure_shadow_layout(renderer_state& renderer, const khaoz_render_shadow_layout& layout) {
    if (calls_.shadows == nullptr)
        throw frame_program_failure{KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN};
    calls_.shadows->configure(renderer, layout);
}

khaoz_render_point_shadow_layout
frame_recording::configure_point_shadows(renderer_state& renderer, const khaoz_render_point_shadow_settings& settings) {
    if (calls_.point_shadows == nullptr)
        throw frame_program_failure{KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN};
    return calls_.point_shadows->configure(renderer, pipelines_, settings);
}

const point_shadow_atlas* frame_recording::point_atlas(bool transient) const noexcept {
    return calls_.point_shadows != nullptr ? calls_.point_shadows->atlas(transient) : nullptr;
}

skin_scene frame_recording::scene_for(const frame_packet& packet, skinned_mesh_lookup meshes) const {
    if (packet.skins.empty())
        return {};
    return {.meshes = meshes,
            .cascades = calls_.shadows != nullptr ? calls_.shadows->fits_for(packet) : cascade_fits{},
            .point_atlas = point_atlas(false) != nullptr};
}

} // namespace khaoz::render
