#pragma once

#include "skin_pass.hpp"
#include "staged_buffer.hpp"

namespace khaoz::render {

class skin_motion_upload;

// Uploads the vertices the CPU deformed and one rigid instance for each kept skin.
class deformed_skin_upload final : public recording_pass {
  public:
    deformed_skin_upload() : recording_pass(recording_slot::frame_begin, timing_group::model) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;

    // Draws the skin at this index of the frame with the bound rigid program.
    void draw(const gfx::recorder& commands, uint32_t index, const packed_skin& skin,
              const skinned_mesh_view& mesh) const;

  private:
    staged_buffer vertices_{{sizeof(deformed_vertex), 4096, gfx::buffer_usage::vertex}};
    staged_buffer instances_{{sizeof(rigid_image), 64, gfx::buffer_usage::vertex}};
};

// Draws deformed skins with the rigid programs and the rigid set of each mesh's material.
class deformed_skin_pass final : public skin_pass {
  public:
    deformed_skin_pass(const deformed_skin_upload& uploads, const skin_motion_upload& motion)
        : skin_pass(true), uploads_(uploads), motion_(motion) {}

    void bind_shared_rows(pass_context& context) override;

  private:
    const frame_pipeline& create_pipeline(pass_context& context, bool dissolving) const override;
    void draw(const gfx::recorder& commands, uint32_t index, const packed_skin& skin,
              const skinned_mesh_view& mesh) const override;

    const deformed_skin_upload& uploads_;
    const skin_motion_upload& motion_;
    gfx::set_handle motion_set_; // Empty in a frame that writes no motion.
};

// The program of a deformed skin over the opaque attachments of this frame.
[[nodiscard]] const frame_pipeline& deformed_pipeline(pass_context& context, bool dissolving);

} // namespace khaoz::render
