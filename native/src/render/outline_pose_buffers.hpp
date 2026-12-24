#pragma once

#include "outline_poses.hpp"
#include "skinned_upload.hpp"

namespace khaoz::render {

// Holds what the outlined skins of a frame draw from: a palette slot per posed part or a stream of deformed vertices.
class outline_pose_buffers {
  public:
    // Takes the program of the posed parts, or nothing for a frame without one.
    void prepare(pass_context& context, const frame_pipeline* posed);
    void record(const pass_context& context) const;
    void publish() noexcept;
    void discard() noexcept;
    void abandon() noexcept;

    [[nodiscard]] gfx::graphics_set_binding palette(const outline_part& part) const noexcept {
        return {2, palette_set_, part.pose * skin_palette_bytes};
    }
    [[nodiscard]] gfx::buffer_handle vertices() const noexcept { return vertices_.buffer(); }

  private:
    staged_buffer palettes_{{sizeof(outline_palette), 4, gfx::buffer_usage::uniform}};
    staged_buffer vertices_{{sizeof(deformed_vertex), 256, gfx::buffer_usage::vertex}};
    gfx::set_handle palette_set_;
};

} // namespace khaoz::render
