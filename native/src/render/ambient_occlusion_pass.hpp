#pragma once

#include "p1_recording_passes.hpp"

#include <optional>

namespace khaoz::render {

class ground_decal_upload;

inline constexpr recording_target ambient_diffuse_target{std::string_view{"ao.diffuse"}};

// The opaque attachments of this frame, with the indirect diffuse image last while ambient occlusion runs.
[[nodiscard]] frame_target_layout opaque_layout(const pass_context& context);
[[nodiscard]] gfx::texture_handle ambient_diffuse_texture(pass_context& context);

class ambient_occlusion_pass final : public recording_pass {
  public:
    explicit ambient_occlusion_pass(ground_decal_upload& decals)
        : recording_pass(recording_slot::after_opaque, timing_group::transparents), decals_(decals) {}

    // Creates everything the request adds. A refusal releases it again and names the creation that failed.
    [[nodiscard]] std::optional<khaoz_render_ambient_occlusion_failure> reserve(pass_context& context);

    pass_access access(const pass_context& context) const override;
    void prepare(pass_context&) override {}
    void record(record_context& context) override;
    void abandon() noexcept override { uniform_.abandon(); }

  private:
    struct fullscreen_draw {
        const frame_pipeline* pipeline{};
        gfx::framebuffer_handle framebuffer;
        gfx::set_handle set;
    };

    void create(pass_context& context);

    ground_decal_upload& decals_;
    pass_uniform<sizeof(ambient_occlusion_image::frame)> uniform_;
    fullscreen_draw horizon_;
    fullscreen_draw composite_;
};

} // namespace khaoz::render
