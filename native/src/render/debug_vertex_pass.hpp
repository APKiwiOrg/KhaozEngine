#pragma once

#include "staged_buffer.hpp"

#include <array>

namespace khaoz::render {

class debug_vertex_pass final : public recording_pass {
  public:
    debug_vertex_pass() : recording_pass(recording_slot::after_opaque) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(pass_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;

  private:
    using view_projection = std::array<float, 16>;
    staged_buffer vertices_{{sizeof(khaoz_render_line_vertex), 256, gfx::buffer_usage::vertex}};
    staged_buffer uniform_{{sizeof(view_projection), 1, gfx::buffer_usage::uniform}};
    const frame_pipeline* pipeline_{};
    gfx::framebuffer_handle framebuffer_;
    gfx::set_handle set_;
};

} // namespace khaoz::render
