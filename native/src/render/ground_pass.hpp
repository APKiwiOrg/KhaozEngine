#pragma once

#include "khaoz/khaoz_assets.h"
#include "p1_recording_passes.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <vector>

namespace khaoz::render {

// Creates the pipelines that the ground of this frame draws with.
void reserve_ground_pipelines(pass_context& context);

// Draws the runs of ground after every rigid one and over the same targets, splat ground before tile ground and each in
// the order of the frame.
class ground_pass final : public recording_pass {
  public:
    explicit ground_pass(const p1_frame_upload& buffers)
        : recording_pass(recording_slot::opaque, timing_group::model), buffers_(buffers) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void bind_shared_rows(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override {}

    static constexpr std::size_t program_count = KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT;

  private:
    const p1_frame_upload& buffers_;
    // The runs that draw, by their number in the frame, and what they bound for the diagnostics.
    std::vector<uint32_t> runs_;
    std::vector<uint32_t> tile_runs_; // Waits for the splat runs while the pass is prepared.
    std::vector<khaoz_render_ground_draw> draws_;
    std::array<const frame_pipeline*, program_count> pipelines_{};
    gfx::framebuffer_handle framebuffer_;
    gfx::set_handle frame_set_;
    gfx::set_handle motion_set_; // Empty in a frame that writes no motion.
};

} // namespace khaoz::render
