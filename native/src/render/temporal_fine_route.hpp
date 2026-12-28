#pragma once

#include "temporal_draws.hpp"

namespace khaoz::render {

inline constexpr recording_target fine_history{std::string_view{"temporal.fine"}};

// The images, pipelines and sets the Fine grid adds to a resolving frame, held in the history's detail resources.
class temporal_fine_route {
  public:
    struct scene_inputs {
        gfx::texture_handle depth;
        gfx::texture_handle motion;
        gfx::texture_handle visibility;
        gfx::resource_binding clamp;
        gfx::resource_binding depth_store;
    };

    // Makes both history slots together, so a later frame asks the device again only for replaced scene inputs.
    void create(pass_context& context, const scene_inputs& scene);
    // The resolve inputs of the frame, which the classification and the resolve both bind first.
    void bind(pass_context& context, std::span<const gfx::resource_binding> resolve_inputs);
    [[nodiscard]] std::span<const temporal_draw> draws() const noexcept { return std::span{draws_}.first(draw_count_); }
    [[nodiscard]] const temporal_draw& update() const noexcept { return update_; }
    // The Fine color this frame read and its classification, for a program that evaluates the resolve again.
    [[nodiscard]] static gfx::set_handle read_set(pass_context& context, std::string_view program,
                                                  gfx::layout_handle layout);

  private:
    enum : uint8_t { classify, resolve, store, draw_limit };

    std::array<temporal_draw, draw_limit> draws_{};
    std::size_t draw_count_{};
    temporal_draw update_;
};

class temporal_resolve_pass;

// Runs after the count probe, which still reads the classification beside the pair this pass writes.
class temporal_fine_update final : public recording_pass {
  public:
    explicit temporal_fine_update(const temporal_resolve_pass& resolve)
        : recording_pass(recording_slot::after_opaque, timing_group::post), resolve_(resolve) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context&) override {}
    void record(record_context& context) override;
    void abandon() noexcept override {}

  private:
    const temporal_resolve_pass& resolve_;
};

} // namespace khaoz::render
