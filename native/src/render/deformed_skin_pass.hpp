#pragma once

#include "p1_recording_passes.hpp"
#include "staged_buffer.hpp"

namespace khaoz::render {

// Uploads the vertices the CPU deformed and one rigid instance for each kept skin.
class deformed_skin_upload final : public recording_pass {
  public:
    deformed_skin_upload() : recording_pass(recording_slot::frame_begin) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(pass_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;

    [[nodiscard]] gfx::buffer_handle vertices() const noexcept { return vertices_.buffer(); }
    [[nodiscard]] gfx::buffer_handle instances() const noexcept { return instances_.buffer(); }

  private:
    staged_buffer vertices_{{sizeof(deformed_vertex), 4096, gfx::buffer_usage::vertex}};
    staged_buffer instances_{{sizeof(rigid_image), 64, gfx::buffer_usage::vertex}};
};

} // namespace khaoz::render
