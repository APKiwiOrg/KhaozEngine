#pragma once

#include "p1_recording_passes.hpp"
#include "temporal_resolve_images.hpp"

namespace khaoz::render {

inline constexpr recording_target temporal_opaque{std::string_view{"temporal.opaque"}};
inline constexpr recording_target resolved_history{std::string_view{"temporal.history"}};
inline constexpr recording_target display_ping_a{std::string_view{"post.display.a"}};
inline constexpr recording_target display_ping_b{std::string_view{"post.display.b"}};

// Every pass here runs on the resolving view alone. A later view of the frame leaves the history and its images alone.
class temporal_uniform_upload final : public recording_pass {
  public:
    temporal_uniform_upload() : recording_pass(recording_slot::frame_begin) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(pass_context& context) override;
    void abandon() noexcept override;

    pass_uniform<sizeof(temporal_resolve_images::resolve)> resolve;
    pass_uniform<sizeof(temporal_resolve_images::depth_store)> depth_store;
    pass_uniform<sizeof(temporal_uniform_images::visibility)> visibility;
};

class temporal_opaque_copy final : public recording_pass {
  public:
    temporal_opaque_copy() : recording_pass(recording_slot::after_opaque) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(pass_context& context) override;
    void abandon() noexcept override {}

  private:
    gfx::texture_handle copy_;
};

class post_uniform_upload;

class temporal_outline_inputs final : public recording_pass {
  public:
    explicit temporal_outline_inputs(const post_uniform_upload& uniforms)
        : recording_pass(recording_slot::after_opaque), uniforms_(uniforms) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(pass_context& context) override;
    void abandon() noexcept override {}

  private:
    const post_uniform_upload& uniforms_;
    const frame_pipeline* pipeline_{};
    gfx::framebuffer_handle framebuffer_;
    gfx::set_handle set_;
};

class temporal_resolve_pass final : public recording_pass {
  public:
    temporal_resolve_pass(const temporal_uniform_upload& uniforms, const directional_shadow_pass* shadows)
        : recording_pass(recording_slot::after_opaque), uniforms_(uniforms), shadows_(shadows) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(pass_context& context) override;
    void abandon() noexcept override { clamp_.abandon(); }

  private:
    struct scene_inputs {
        gfx::texture_handle color;
        gfx::texture_handle opaque;
        gfx::texture_handle depth;
        gfx::texture_handle motion;
        gfx::texture_handle visibility;
    };

    struct draw {
        const frame_pipeline* pipeline{};
        gfx::framebuffer_handle target;
        gfx::set_handle set;
    };

    [[nodiscard]] bool current_visibility_lit(const pass_context& context) const noexcept;
    void prepare_split(pass_context& context, const scene_inputs& inputs);
    void prepare_fused(pass_context& context, const scene_inputs& inputs);
    [[nodiscard]] std::string_view certificate_variant() const noexcept { return certified_ ? "certified" : "checked"; }

    const temporal_uniform_upload& uniforms_;
    const directional_shadow_pass* shadows_;
    gfx::owned_handle<gfx::object_kind::sampler> clamp_;
    std::array<draw, 2> draws_{};
    gfx::texture_handle visibility_;
    bool visibility_lit_{};
    bool certified_{};
};

} // namespace khaoz::render
