#pragma once

#include "p1_recording_passes.hpp"

namespace khaoz::render {

class skinned_upload;

// Draws after the blob decals, so a caster hides its own blob.
class skinned_geometry_pass final : public recording_pass {
  public:
    explicit skinned_geometry_pass(const skinned_upload& uploads)
        : recording_pass(recording_slot::opaque), uploads_(uploads) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void bind_shared_rows(pass_context& context) override;
    void record(pass_context& context) override;
    void abandon() noexcept override {}

  private:
    const skinned_upload& uploads_;
    std::array<const frame_pipeline*, 2> pipelines_{};
    gfx::framebuffer_handle framebuffer_;
    gfx::set_handle frame_set_;
    gfx::set_handle palette_set_;
};

// Creates both skinned pipelines for the opaque attachments of this frame, skins queued or not.
void reserve_skinned_pipelines(pass_context& context);

} // namespace khaoz::render
