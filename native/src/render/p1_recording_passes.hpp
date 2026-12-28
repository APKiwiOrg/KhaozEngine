#pragma once

#include "recording_pass.hpp"

#include <memory>

namespace khaoz::render {

class directional_shadow_pass;
class point_shadow_pass;

struct p1_vertex_buffer {
    uint32_t stride;
    uint32_t minimum;
    gfx::owned_handle<gfx::object_kind::buffer> storage{};
    uint32_t capacity{};
    void ensure(gfx::device gpu, uint32_t count);
};

template <uint32_t Bytes> class pass_uniform {
  public:
    void ensure(gfx::device gpu) {
        if (buffer_.borrow().id() == 0)
            buffer_ = gpu.create_buffer(Bytes, gfx::buffer_usage::uniform);
    }

    void abandon() noexcept { buffer_.abandon(); }
    [[nodiscard]] gfx::buffer_handle buffer() const noexcept { return buffer_.borrow(); }
    [[nodiscard]] gfx::resource_binding binding() const noexcept { return {buffer().id(), 0, Bytes}; }

  private:
    gfx::owned_handle<gfx::object_kind::buffer> buffer_;
};

struct motion_buffers {
    pass_uniform<sizeof(motion_images::frame)> frame;
    p1_vertex_buffer slots{sizeof(float), 256};
    gfx::owned_handle<gfx::object_kind::buffer> transforms;
    uint32_t capacity{};

    void abandon() noexcept;
};

struct p1_frame_upload final : recording_pass {
    p1_frame_upload() : recording_pass(recording_slot::frame_begin, timing_group::model) {}

    pass_access access(const pass_context&) const override { return {}; }
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;
    [[nodiscard]] const motion_buffers* motion() const noexcept { return replace_ ? pending_.get() : live_.get(); }

    pass_uniform<sizeof(packed_frame_images::final)> blit;
    p1_vertex_buffer instances{sizeof(rigid_image), 64};

  private:
    std::unique_ptr<motion_buffers> live_;
    std::unique_ptr<motion_buffers> pending_;
    bool replace_{};
};

struct opaque_target {
    const frame_pipeline* pipeline{};
    gfx::framebuffer_handle framebuffer;
};

[[nodiscard]] opaque_target prepare_opaque_target(pass_context& context);

// What a program with the inputs of the rigid ones reads from stream 2 in a frame that writes motion.
struct motion_input {
    gfx::vertex_stream stream{sizeof(float), 1};
    gfx::vertex_format format{gfx::vertex_format::float1};
};

// A program with the inputs and set 0 of the rigid material programs, over the opaque attachments.
[[nodiscard]] const frame_pipeline& rigid_pipeline(pass_context& context, std::string_view program,
                                                   const motion_input& motion = {});
[[nodiscard]] std::span<const recording_target> opaque_attachments(const pass_context& context);
[[nodiscard]] gfx::framebuffer_handle opaque_framebuffer(pass_context& context);
void enable_depth(gfx::pipeline_desc& pipeline, gfx::compare comparison, bool write);

class p1_opaque final : public recording_pass {
  public:
    explicit p1_opaque(const p1_frame_upload& buffers, const directional_shadow_pass* shadows = nullptr,
                       const point_shadow_pass* point_shadows = nullptr)
        : recording_pass(recording_slot::opaque, timing_group::model), buffers_(buffers), shadows_(shadows),
          point_shadows_(point_shadows) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override {}

  private:
    void draw_rigid(record_context& context) const;

    const p1_frame_upload& buffers_;
    const directional_shadow_pass* shadows_;
    const point_shadow_pass* point_shadows_;
    gfx::set_handle motion_set_;
    opaque_target target_;
};

// A resolving view draws its background ahead of the opaque copy, so the copy holds it. Every other view draws it last.
enum class background_stage : uint8_t { before_opaque_copy, ordinary };

[[nodiscard]] inline bool draws_background(background_stage stage, const pass_context& context) noexcept {
    return context.frame.temporal.resolve() == (stage == background_stage::before_opaque_copy);
}

class p1_starfield final : public recording_pass {
  public:
    explicit p1_starfield(background_stage stage)
        : recording_pass(recording_slot::after_opaque, timing_group::transparents), stage_(stage) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override { uniform_.abandon(); }

  private:
    background_stage stage_;
    pass_uniform<sizeof(packed_frame_images::starfield)> uniform_;
    gfx::framebuffer_handle framebuffer_;
    const frame_pipeline* pipeline_{};
    gfx::set_handle set_;
};

class p1_blit final : public recording_pass {
  public:
    explicit p1_blit(const p1_frame_upload& buffers)
        : recording_pass(recording_slot::final_blit, timing_group::post), buffers_(buffers) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override {}

  private:
    const p1_frame_upload& buffers_;
    const frame_pipeline* pipeline_{};
    gfx::set_handle set_;
};

class p1_lines final : public recording_pass {
  public:
    p1_lines() : recording_pass(recording_slot::display_lines, timing_group::transparents) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override;

  private:
    pass_uniform<sizeof(packed_frame_images::display_view_projection)> uniform_;
    p1_vertex_buffer vertices_{sizeof(khaoz_render_line_vertex), 256};
    const frame_pipeline* pipeline_{};
    gfx::set_handle set_;
};

void upload(const gfx::recorder& commands, gfx::buffer_handle destination, const auto& data) {
    commands.update_buffer(destination, 0, std::as_bytes(std::span{data}));
}

inline void bind(const gfx::recorder& commands, const frame_pipeline& pipeline, gfx::set_handle set) {
    pipeline.bind(commands, std::array{gfx::graphics_set_binding{0, set}});
}

inline void fullscreen(const gfx::recorder& commands, const frame_pipeline& pipeline, gfx::set_handle set) {
    bind(commands, pipeline, set);
    commands.draw(3);
}

inline gfx::pipeline_desc post_pipeline(const frame_outputs& outputs) {
    gfx::pipeline_desc description{.depth_clip = false};
    outputs.apply(description);
    return description;
}

} // namespace khaoz::render
