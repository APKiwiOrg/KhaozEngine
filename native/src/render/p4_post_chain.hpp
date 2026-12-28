#pragma once

#include "p1_recording_passes.hpp"

namespace khaoz::render {

class post_uniform_upload final : public recording_pass {
  public:
    post_uniform_upload() : recording_pass(recording_slot::frame_begin, timing_group::post) {}

    pass_access access(const pass_context&) const override { return {}; }
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override;

    pass_uniform<sizeof(distortion_images::apply)> apply;
    pass_uniform<sizeof(packed_frame_images::tone)> tone;
    pass_uniform<sizeof(packed_frame_images::edge)> edge;
    pass_uniform<sizeof(post_filter_images::palette)> palette;
    pass_uniform<sizeof(post_filter_images::fxaa)> fxaa;
    pass_uniform<sizeof(post_filter_images::sharpen)> sharpen;
    pass_uniform<sizeof(bloom_filter_images::bright)> bright;
    pass_uniform<sizeof(bloom_filter_images::horizontal)> horizontal;
    pass_uniform<sizeof(bloom_filter_images::vertical)> vertical;
    pass_uniform<sizeof(bloom_filter_images::composite)> composite;
};

class p4_post_chain final : public recording_pass {
  public:
    explicit p4_post_chain(const post_uniform_upload& uniforms)
        : recording_pass(recording_slot::post_chain, timing_group::post), uniforms_(uniforms) {}

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context& context) override;
    void record(record_context& context) override;
    void abandon() noexcept override { point_clamp_.abandon(); }

  private:
    void prepare_hop(pass_context& context, post_chain_targets& chain, const post_hop& hop);
    void prepare_bloom(pass_context& context, post_chain_targets& chain, const post_hop& hop);
    void prepare_tone(pass_context& context, post_chain_targets& chain, gfx::texture_handle output,
                      const std::array<gfx::resource_binding, 3>& bindings);
    void add_draw(pass_context& context, post_chain_targets& chain, frame_pipeline_request program,
                  std::string_view set_name, gfx::texture_handle output,
                  std::span<const gfx::resource_binding> bindings);

    struct draw {
        const frame_pipeline* pipeline{};
        gfx::framebuffer_handle target;
        gfx::set_handle set;
    };

    [[nodiscard]] static draw prepare_draw(pass_context& context, post_chain_targets& chain,
                                           frame_pipeline_request program, std::string_view set_name,
                                           gfx::framebuffer_handle target,
                                           std::span<const gfx::resource_binding> bindings);

    const post_uniform_upload& uniforms_;
    // The sharpen ring repeats the edge at the frame border, where the shared point sampler wraps.
    gfx::owned_handle<gfx::object_kind::sampler> point_clamp_;
    std::array<draw, 9> draws_{};
    std::size_t draw_count_{};
};

} // namespace khaoz::render
