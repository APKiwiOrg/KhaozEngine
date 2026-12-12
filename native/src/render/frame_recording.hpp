#pragma once

#include "recording_pass.hpp"

namespace khaoz::render {

class directional_shadow_pass;

class frame_recording {
  public:
    explicit frame_recording(const khaoz_render_renderer_desc& desc);
    frame_recording(const khaoz_render_renderer_desc& desc, pass_list passes,
                    std::span<const recorded_diagnostic_reader> readers);

    khaoz_render_record_results record(renderer_state& renderer, const prepared_frame& frame,
                                       gfx::command_handle commands, gfx::framebuffer_handle target);
    void configure_shadow_layout(renderer_state& renderer, const khaoz_render_shadow_layout& layout);
    khaoz_status copy_diagnostics(recorded_diagnostics_copy output, khaoz_render_refusal& refusal) const noexcept {
        return diagnostics_.copy(output, refusal, readers_);
    }
    void abandon() noexcept;

  private:
    frame_outputs outputs_;
    frame_pipeline_cache pipelines_;
    frame_target_cache targets_;
    directional_shadow_pass* shadows_{};
    pass_list passes_;
    std::vector<recorded_diagnostic_reader> readers_;
    recorded_frame_diagnostics diagnostics_;
};

} // namespace khaoz::render
