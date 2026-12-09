#pragma once

#include "gfx/recorder.hpp"
#include "program_table.hpp"

#include <exception>

namespace khaoz::render {

struct frame_outputs {
    std::array<gfx::color_attachment, 8> colors{};
    uint32_t count{};
    std::optional<gfx::depth_attachment> depth;
    uint32_t samples{};

    explicit frame_outputs(const khaoz_render_renderer_desc& desc);
    void apply(gfx::pipeline_desc& pipeline) const;
};

class frame_program_failure final : public std::exception {
  public:
    frame_program_failure(khaoz_status status, const khaoz_render_program_refusal& refusal) noexcept
        : status(status), refusal(refusal) {}
    explicit frame_program_failure(khaoz_render_reason reason) noexcept : status(KHAOZ_ERROR_UNSUPPORTED) {
        refusal.render.reason = reason;
    }

    [[nodiscard]] const char* what() const noexcept override {
        return "The renderer could not resolve a frame program";
    }

    const khaoz_status status;
    khaoz_render_program_refusal refusal{};
};

class frame_pipeline {
  public:
    void ensure(gfx::device gpu, program_table& programs, const resource_registry& resources, std::string_view id,
                gfx::pipeline_desc description, gfx::layout_handle existing_layout = {});
    void bind(const gfx::recorder& commands, gfx::set_handle set) const;
    void abandon() noexcept;

    [[nodiscard]] gfx::layout_handle layout() const noexcept { return layout_; }
    [[nodiscard]] gfx::pipeline_handle pipeline() const noexcept { return pipeline_.borrow(); }

  private:
    gfx::owned_handle<gfx::object_kind::resource_layout> owned_layout_;
    gfx::owned_handle<gfx::object_kind::pipeline> pipeline_;
    gfx::layout_handle layout_;
};

inline constexpr gfx::pixel_format frame_color_format = gfx::pixel_format::rgba16_float;
inline constexpr gfx::pixel_format frame_normal_format = gfx::pixel_format::rgba8_unorm;
inline constexpr gfx::pixel_format frame_depth_color_format = gfx::pixel_format::r32_float;
inline constexpr gfx::pixel_format frame_depth_format = gfx::pixel_format::d32_float_s8_uint;

gfx::pipeline_desc rigid_pipeline();
gfx::pipeline_desc starfield_pipeline();
gfx::pipeline_desc post_pipeline();
gfx::pipeline_desc blit_pipeline(const frame_outputs& outputs);
gfx::pipeline_desc line_pipeline(const frame_outputs& outputs);

} // namespace khaoz::render
