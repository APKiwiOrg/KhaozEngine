#pragma once

#include "recording_meshes.hpp"
#include "recording_pass.hpp"
#include "rigid_binding_table.hpp"
#include "temporal_history.hpp"

namespace khaoz::render {

class ambient_occlusion_pass;
class directional_shadow_pass;
class atmosphere_pass;
class point_shadow_pass;
class temporal_resolve_pass;
class temporal_count_probe;
class water_caustic_pass;
class water_ocean_pass;
struct temporal_count_grid;
struct point_shadow_atlas;

// The passes a recording also calls outside their slots. A list without one leaves it null.
struct recording_calls {
    directional_shadow_pass* shadows{};
    atmosphere_pass* atmosphere{};
    point_shadow_pass* point_shadows{};
    ambient_occlusion_pass* ambient_occlusion{};
    temporal_resolve_pass* temporal_resolve{};
    const temporal_count_probe* temporal_counts{};
    const water_caustic_pass* caustics{};
    const water_ocean_pass* ocean{};
};

class frame_recording {
  public:
    explicit frame_recording(const khaoz_render_renderer_desc& desc);
    frame_recording(const khaoz_render_renderer_desc& desc, pass_list passes,
                    std::span<const recorded_diagnostic_reader> readers, recording_calls calls = {});

    khaoz_render_record_results record(renderer_state& renderer, const prepared_frame& frame,
                                       gfx::command_handle commands, gfx::framebuffer_handle target,
                                       bool measure_timing = false);
    // The sets of the last record would keep the memory of a released asset until another one follows, if any does.
    void release_sets_naming(uint64_t resource) { targets_.release_sets_naming(resource); }
    void configure_shadow_layout(renderer_state& renderer, const khaoz_render_shadow_layout& layout);
    khaoz_render_point_shadow_layout configure_point_shadows(renderer_state& renderer,
                                                             const khaoz_render_point_shadow_settings& settings);
    [[nodiscard]] const point_shadow_atlas* point_atlas(bool transient) const noexcept;
    [[nodiscard]] skin_scene scene_for(const frame_packet& packet, skinned_mesh_lookup meshes) const;
    khaoz_status copy_diagnostics(recorded_diagnostics_copy output, khaoz_render_refusal& refusal) const noexcept {
        return diagnostics_.copy(output, refusal, readers_);
    }
    [[nodiscard]] std::optional<recorded_lut> atmosphere_lut(uint32_t kind) const noexcept;
    [[nodiscard]] std::optional<recorded_lut> cascade_atlas(uint32_t kind) const noexcept;
    [[nodiscard]] std::optional<recorded_lut> recorded_image(uint32_t kind) const;
    [[nodiscard]] uint32_t caustic_layers() const noexcept;
    [[nodiscard]] std::optional<recorded_buffer> ocean_foam(uint32_t kind) const noexcept;
    [[nodiscard]] std::optional<temporal_count_grid> armed_counts(uint32_t kind) const noexcept;
    [[nodiscard]] bool ambient_occlusion_refused() const noexcept {
        return diagnostics_.ambient_occlusion_failure.has_value();
    }
    [[nodiscard]] const khaoz_render_temporal_diagnostics& recorded_temporal() const noexcept { return temporal_; }
    [[nodiscard]] bool all_passes_have_timing_groups() const noexcept;
    void abandon() noexcept;

  private:
    frame_outputs outputs_;
    frame_pipeline_cache pipelines_;
    frame_target_cache targets_;
    temporal_history history_;
    display_post_targets display_;
    rigid_binding_table rows_;
    recording_meshes meshes_;
    recording_mesh_bindings mesh_sets_;
    khaoz_render_temporal_diagnostics temporal_{};
    recording_calls calls_;
    pass_list passes_;
    std::vector<recorded_diagnostic_reader> readers_;
    bool keeps_uploads_;
    recorded_frame_diagnostics diagnostics_;
};

} // namespace khaoz::render
