#pragma once

#include "p1_recording_passes.hpp"

namespace khaoz::render {

class ground_decal_upload final : public recording_pass {
  public:
    ground_decal_upload() : recording_pass(recording_slot::frame_begin) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(pass_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override { pending_.reset(); }
    void abandon() noexcept override;

    // Creates the blob pipeline and framebuffer that also attenuate the indirect diffuse, blobs queued or not.
    void reserve_ambient_blobs(pass_context& context);

    [[nodiscard]] gfx::layout_handle layout() const noexcept { return layout_.borrow(); }
    [[nodiscard]] gfx::resource_binding frame() const noexcept;
    [[nodiscard]] gfx::buffer_handle instances() const noexcept {
        return (pending_ ? pending_ : live_)->storage.borrow();
    }

  private:
    void ensure_layout(gfx::device gpu);

    gfx::owned_handle<gfx::object_kind::resource_layout> layout_;
    pass_uniform<sizeof(ground_decal_images::frame)> frame_;
    std::unique_ptr<p1_vertex_buffer> live_;
    std::unique_ptr<p1_vertex_buffer> pending_;
};

class ground_decal_pass final : public recording_pass {
  public:
    ground_decal_pass(decal_stage stage, const ground_decal_upload& uploads)
        : recording_pass(stage == decal_stage::blob_shadows ? recording_slot::opaque : recording_slot::after_opaque),
          stage_(stage), uploads_(uploads) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(pass_context& context) override;
    void abandon() noexcept override {}

  private:
    decal_stage stage_;
    const ground_decal_upload& uploads_;
    std::array<const frame_pipeline*, 4> pipelines_{};
    gfx::framebuffer_handle framebuffer_;
    gfx::set_handle set_;
};

} // namespace khaoz::render
