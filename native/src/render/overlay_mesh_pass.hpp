#pragma once

#include "overlay_mesh_images.hpp"
#include "recording_pass.hpp"
#include "staged_buffer.hpp"

namespace khaoz::render {

class overlay_mesh_pass final : public recording_pass {
  public:
    overlay_mesh_pass() : recording_pass(recording_slot::after_opaque, timing_group::transparents) {}

    [[nodiscard]] pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override { slots_.publish(); }
    void discard() noexcept override { slots_.discard(); }
    void abandon() noexcept override { slots_.abandon(); }

  private:
    staged_buffer slots_{{sizeof(overlay_mesh_slot), 8, gfx::buffer_usage::uniform}};
    const frame_pipeline* pipeline_{};
    gfx::framebuffer_handle framebuffer_;
    gfx::set_handle set_;
};

} // namespace khaoz::render
