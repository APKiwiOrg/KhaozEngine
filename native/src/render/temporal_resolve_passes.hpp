#pragma once

#include "temporal_fine_route.hpp"
#include "temporal_resolve_images.hpp"

#include <optional>

namespace khaoz::render {

inline constexpr recording_target temporal_opaque{std::string_view{"temporal.opaque"}};
inline constexpr recording_target resolved_history{std::string_view{"temporal.history"}};
inline constexpr recording_target display_ping_a{std::string_view{"post.display.a"}};
inline constexpr recording_target display_ping_b{std::string_view{"post.display.b"}};

// Every pass here runs on the resolving view alone. A later view of the frame leaves the history and its images alone.
class temporal_uniform_upload final : public recording_pass {
  public:
    temporal_uniform_upload() : recording_pass(recording_slot::frame_begin, timing_group::post) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override;

    pass_uniform<sizeof(temporal_resolve_images::resolve)> resolve;
    pass_uniform<sizeof(temporal_resolve_images::depth_store)> depth_store;
    pass_uniform<sizeof(temporal_uniform_images::visibility)> visibility;
    pass_uniform<sizeof(float) * 4> debug_mode;
};

class temporal_opaque_copy final : public recording_pass {
  public:
    temporal_opaque_copy() : recording_pass(recording_slot::after_opaque, timing_group::transparents) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override {}

  private:
    gfx::texture_handle copy_;
};

class post_uniform_upload;

class temporal_outline_inputs final : public recording_pass {
  public:
    explicit temporal_outline_inputs(const post_uniform_upload& uniforms)
        : recording_pass(recording_slot::after_opaque, timing_group::post), uniforms_(uniforms) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override {}

  private:
    const post_uniform_upload& uniforms_;
    const frame_pipeline* pipeline_{};
    gfx::framebuffer_handle framebuffer_;
    gfx::set_handle set_;
};

// Whether the resolve of this record keeps Fine history, which a refused creation can take back.
[[nodiscard]] bool resolves_fine(const pass_context& context) noexcept;

// What this frame's resolve read. A later pass evaluates the same pixels again over it.
struct resolve_evaluation {
    std::array<gfx::resource_binding, 12> inputs{};
    bool certified{};

    // The certified programs declare no visibility input.
    [[nodiscard]] std::span<const gfx::resource_binding> bindings() const noexcept {
        return std::span{inputs}.first(certified ? 9 : inputs.size());
    }
    [[nodiscard]] std::string_view variant() const noexcept { return certified ? "certified" : "checked"; }
};

[[nodiscard]] inline bool counts_resolve(const prepared_frame& frame) noexcept {
    return frame.temporal.resolve() && frame.temporal_resolve.counts_requested != 0;
}

[[nodiscard]] inline bool shows_resolve(const prepared_frame& frame) noexcept {
    return frame.temporal.resolve() &&
           frame.temporal.primary.diagnostics.debug_mode > KHAOZ_RENDER_DEBUG_MOTION_VECTORS;
}

// The Display and Fine program of a pass that evaluates the resolve again. A debug view also binds the shown mode.
struct resolve_replay {
    std::string_view display;
    std::string_view fine;
    bool shows_view;

    [[nodiscard]] bool runs(const prepared_frame& frame) const noexcept {
        return shows_view ? shows_resolve(frame) : counts_resolve(frame);
    }
};
inline constexpr resolve_replay count_replay{"temporal.probe", "temporal.detail-probe", false};
inline constexpr resolve_replay debug_replay{"temporal.debug", "temporal.detail-debug", true};
inline constexpr gfx::pixel_format count_grid_format = gfx::pixel_format::rgba8_unorm;

class temporal_resolve_pass final : public recording_pass {
  public:
    temporal_resolve_pass(temporal_uniform_upload& uniforms, const directional_shadow_pass* shadows)
        : recording_pass(recording_slot::after_opaque, timing_group::post), uniforms_(uniforms), shadows_(shadows) {}

    // Creates everything only Fine asks for in this frame. A refusal names the creation that failed.
    [[nodiscard]] std::optional<khaoz_render_history_detail_failure> reserve(pass_context& context);

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override { clamp_.abandon(); }

    [[nodiscard]] const temporal_fine_route& fine() const noexcept { return fine_; }
    // Evaluates this frame's resolve again over what it read. The caller sets the target of the draw.
    [[nodiscard]] temporal_draw replay(pass_context& context, const resolve_replay& again) const;

  private:
    struct scene_inputs {
        gfx::texture_handle color;
        gfx::texture_handle opaque;
        gfx::texture_handle depth;
        gfx::texture_handle motion;
        gfx::texture_handle visibility;
    };

    [[nodiscard]] scene_inputs ensure_shared(pass_context& context);
    [[nodiscard]] bool current_visibility_lit(const pass_context& context) const noexcept;
    [[nodiscard]] resolve_evaluation evaluate(pass_context& context, const scene_inputs& inputs, bool certified) const;
    void prepare_split(pass_context& context, const scene_inputs& inputs);
    void prepare_fused(pass_context& context, const scene_inputs& inputs);

    temporal_uniform_upload& uniforms_;
    const directional_shadow_pass* shadows_;
    gfx::owned_handle<gfx::object_kind::sampler> clamp_;
    temporal_fine_route fine_;
    std::array<temporal_draw, 2> draws_{};
    resolve_evaluation evaluation_;
    gfx::texture_handle visibility_;
    bool visibility_lit_{};
};

} // namespace khaoz::render
