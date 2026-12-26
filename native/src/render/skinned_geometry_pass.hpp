#pragma once

#include "skin_pass.hpp"

namespace khaoz::render {

class skin_motion_upload;
class skinned_upload;

// Draws skins that the vertex shader deforms from their palettes.
class skinned_geometry_pass final : public skin_pass {
  public:
    skinned_geometry_pass(const skinned_upload& uploads, const skin_motion_upload& motion)
        : skin_pass(false), uploads_(uploads), motion_(motion) {}

    void bind_shared_rows(pass_context& context) override;

  private:
    const frame_pipeline& create_pipeline(pass_context& context, bool dissolving) const override;
    void draw(const gfx::recorder& commands, uint32_t index, const packed_skin& skin,
              const skinned_mesh_view& mesh) const override;

    const skinned_upload& uploads_;
    const skin_motion_upload& motion_;
    gfx::set_handle frame_set_;
    gfx::set_handle palette_set_;
    gfx::set_handle motion_set_; // Empty in a frame that writes no motion.
};

// Creates the pipelines of both skinning arms for the opaque attachments of this frame, skins queued or not.
void reserve_skinned_pipelines(pass_context& context);

} // namespace khaoz::render
