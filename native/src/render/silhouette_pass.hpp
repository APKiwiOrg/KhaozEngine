#pragma once

#include "recording_pass.hpp"
#include "silhouette_images.hpp"
#include "staged_buffer.hpp"

namespace khaoz::render {

// Draws the queued inverted hulls into the model targets, behind whatever geometry is nearer.
class silhouette_pass final : public recording_pass {
  public:
    silhouette_pass() : recording_pass(recording_slot::after_opaque, timing_group::transparents) {}

    [[nodiscard]] pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void bind_shared_rows(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override { slots_.publish(); }
    void discard() noexcept override { slots_.discard(); }
    void abandon() noexcept override { slots_.abandon(); }

  private:
    staged_buffer slots_{{sizeof(silhouette_slot), 4, gfx::buffer_usage::uniform}};
    const frame_pipeline* pipeline_{};
    gfx::framebuffer_handle framebuffer_;
    gfx::set_handle draw_set_;
    gfx::set_handle interior_set_;
};

} // namespace khaoz::render
