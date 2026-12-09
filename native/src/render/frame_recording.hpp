#pragma once

#include "recording_pass.hpp"

namespace khaoz::render {

class frame_recording {
  public:
    explicit frame_recording(const khaoz_render_renderer_desc& desc);
    frame_recording(const khaoz_render_renderer_desc& desc, pass_list passes);

    khaoz_render_record_results record(renderer_state& renderer, const prepared_frame& frame,
                                       gfx::command_handle commands, gfx::framebuffer_handle target);
    [[nodiscard]] const recorded_frame_diagnostics& diagnostics() const noexcept { return diagnostics_; }
    void abandon() noexcept;

  private:
    frame_outputs outputs_;
    frame_pipeline_cache pipelines_;
    frame_target_cache targets_;
    pass_list passes_;
    recorded_frame_diagnostics diagnostics_;
};

} // namespace khaoz::render
