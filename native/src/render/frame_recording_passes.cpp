#include "frame_recording.hpp"

#include "ambient_occlusion_pass.hpp"
#include "directional_shadow_pass.hpp"
#include "ground_decal_pass.hpp"
#include "p1_recording_passes.hpp"
#include "p4_environment_passes.hpp"
#include "p4_output_passes.hpp"
#include "p4_post_chain.hpp"
#include "p4_screen_effects.hpp"
#include "point_light_pass.hpp"
#include "point_shadow_pass.hpp"
#include "temporal_resolve_passes.hpp"

namespace khaoz::render {
namespace {

pass_list production_passes(directional_shadow_pass*& shadows, point_shadow_pass*& point_shadows,
                            atmosphere_pass*& atmosphere, ambient_occlusion_pass*& ambient_occlusion) {
    pass_list passes;
    auto snapshot = std::make_unique<transition_snapshot>();
    const auto& frozen = *snapshot;
    passes.push_back(std::move(snapshot));
    auto environment = std::make_unique<atmosphere_pass>();
    atmosphere = environment.get();
    passes.push_back(std::move(environment));
    auto upload = std::make_unique<p1_frame_upload>();
    const auto& buffers = *upload;
    passes.push_back(std::move(upload));
    auto post_upload = std::make_unique<post_uniform_upload>();
    const auto& uniforms = *post_upload;
    passes.push_back(std::move(post_upload));
    auto temporal_upload = std::make_unique<temporal_uniform_upload>();
    const auto& temporal = *temporal_upload;
    passes.push_back(std::move(temporal_upload));
    auto decal_upload = std::make_unique<ground_decal_upload>();
    auto& decals = *decal_upload;
    passes.push_back(std::move(decal_upload));
    auto shadow = std::make_unique<directional_shadow_pass>(buffers);
    shadows = shadow.get();
    passes.push_back(std::move(shadow));
    auto point = std::make_unique<point_shadow_pass>(buffers);
    point_shadows = point.get();
    passes.push_back(std::move(point));
    passes.push_back(std::make_unique<point_light_pass>(point_shadows));
    passes.push_back(std::make_unique<p1_opaque>(buffers, shadows, point_shadows));
    passes.push_back(std::make_unique<p4_scene_resolve>(scene_resolve_stage::blob_depth));
    passes.push_back(std::make_unique<ground_decal_pass>(decal_stage::blob_shadows, decals));
    auto occlusion = std::make_unique<ambient_occlusion_pass>(decals);
    ambient_occlusion = occlusion.get();
    passes.push_back(std::move(occlusion));
    passes.push_back(std::make_unique<sky_background_pass>(background_stage::before_opaque_copy));
    passes.push_back(std::make_unique<p1_starfield>(background_stage::before_opaque_copy));
    passes.push_back(std::make_unique<temporal_opaque_copy>());
    passes.push_back(std::make_unique<p4_scene_resolve>(scene_resolve_stage::depth_normal));
    passes.push_back(std::make_unique<sky_background_pass>(background_stage::ordinary));
    passes.push_back(std::make_unique<p1_starfield>(background_stage::ordinary));
    passes.push_back(std::make_unique<ground_decal_pass>(decal_stage::ground_decals, decals));
    passes.push_back(std::make_unique<p4_scene_resolve>(scene_resolve_stage::color));
    passes.push_back(std::make_unique<distortion_pass>());
    passes.push_back(std::make_unique<temporal_outline_inputs>(uniforms));
    auto resolve = std::make_unique<temporal_resolve_pass>(temporal, shadows);
    const auto& resolved = *resolve;
    passes.push_back(std::move(resolve));
    passes.push_back(std::make_unique<temporal_fine_update>(resolved));
    passes.push_back(std::make_unique<p4_post_chain>(uniforms));
    passes.push_back(std::make_unique<p4_downsample>());
    passes.push_back(std::make_unique<p1_blit>(buffers));
    passes.push_back(std::make_unique<motion_vectors_view>());
    passes.push_back(std::make_unique<p1_lines>());
    passes.push_back(std::make_unique<transition_overlay>(frozen));
    return passes;
}

} // namespace

frame_recording::frame_recording(const khaoz_render_renderer_desc& desc)
    : outputs_(desc), passes_(production_passes(shadows_, point_shadows_, atmosphere_, ambient_occlusion_)),
      readers_(recorded_diagnostics_readers) {}

std::optional<recorded_lut> frame_recording::atmosphere_lut(uint32_t kind) const noexcept {
    if (diagnostics_.recorded && atmosphere_ != nullptr)
        return atmosphere_->lookup_lut(kind);
    return std::nullopt;
}

void frame_recording::configure_shadow_layout(renderer_state& renderer, const khaoz_render_shadow_layout& layout) {
    if (shadows_ == nullptr)
        throw frame_program_failure{KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN};
    shadows_->configure(renderer, layout);
}

khaoz_render_point_shadow_layout
frame_recording::configure_point_shadows(renderer_state& renderer, const khaoz_render_point_shadow_settings& settings) {
    if (point_shadows_ == nullptr)
        throw frame_program_failure{KHAOZ_RENDER_REASON_PROGRAM_UNKNOWN};
    return point_shadows_->configure(renderer, pipelines_, settings);
}

const point_shadow_atlas* frame_recording::point_atlas(bool transient) const noexcept {
    return point_shadows_ != nullptr ? point_shadows_->atlas(transient) : nullptr;
}

} // namespace khaoz::render
