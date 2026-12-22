#pragma once

#include "frame_output_signature.hpp"
#include "pass_resources.hpp"
#include "temporal_state.hpp"

namespace khaoz::render {

struct pass_context;

// The display-size chain images of a resolving view, apart from the scene targets a later view can replace.
class display_post_targets {
  public:
    // The chain's sets name history images, so replaced history takes every image and set here with it.
    void prepare(gfx::device gpu, const temporal_frame& frame, uint32_t history_generation);
    [[nodiscard]] pass_resources& resources() noexcept { return resources_; }
    void abandon() noexcept { resources_.abandon(); }

  private:
    pass_resources resources_;
    uint32_t history_generation_{};
};

// The images one view's post chain works on: the scene targets, or the resolved history and the display images.
class post_chain_targets {
  public:
    explicit post_chain_targets(pass_context& context);

    // The color target stands for the chain source, whichever image holds it.
    [[nodiscard]] gfx::texture_handle texture(frame_target target);
    [[nodiscard]] gfx::texture_desc describe(uint32_t width, uint32_t height) const;
    [[nodiscard]] pass_resources& resources() noexcept { return resources_; }
    [[nodiscard]] uint32_t width() const noexcept { return width_; }
    [[nodiscard]] uint32_t height() const noexcept { return height_; }
    // The history source alternates between two images, so the sets that read it alternate with it.
    [[nodiscard]] uint32_t source_slot() const noexcept;

  private:
    pass_context& context_;
    bool resolved_;
    pass_resources& resources_;
    uint32_t width_;
    uint32_t height_;
};

} // namespace khaoz::render
