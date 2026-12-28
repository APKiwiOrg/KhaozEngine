#pragma once

#include "p1_recording_passes.hpp"

#include <memory>
#include <string_view>

namespace khaoz::render {

inline constexpr std::string_view distortion_field = "effects.distortion";

class distortion_pass final : public recording_pass {
  public:
    distortion_pass() : recording_pass(recording_slot::after_opaque, timing_group::transparents) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override;

  private:
    pass_uniform<sizeof(distortion_images::frame)> uniform_;
    p1_vertex_buffer vertices_{sizeof(distortion_images::instance), 64};
    const frame_pipeline* pipeline_{};
    gfx::framebuffer_handle framebuffer_;
    gfx::set_handle set_;
};

class transition_snapshot final : public recording_pass {
  public:
    transition_snapshot() : recording_pass(recording_slot::frame_begin, timing_group::transparents) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void publish() noexcept override;
    void discard() noexcept override;
    void abandon() noexcept override;
    [[nodiscard]] gfx::texture_handle texture() const noexcept;

  private:
    struct snapshot {
        gfx::texture_desc description;
        gfx::owned_handle<gfx::object_kind::texture> image;
    };

    std::unique_ptr<snapshot> live_;
    std::unique_ptr<snapshot> pending_;
    bool replace_{};
};

class transition_overlay final : public recording_pass {
  public:
    explicit transition_overlay(const transition_snapshot& snapshot)
        : recording_pass(recording_slot::after_lines, timing_group::transparents), snapshot_(snapshot) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override { uniform_.abandon(); }

  private:
    const transition_snapshot& snapshot_;
    pass_uniform<sizeof(transition_image::uniform)> uniform_;
    const frame_pipeline* pipeline_{};
    gfx::set_handle set_;
};

} // namespace khaoz::render
