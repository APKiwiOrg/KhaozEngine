#pragma once

#include "recording_pass.hpp"

namespace khaoz::render {

// The programs of a draw over the model targets, for targets without and with a motion attachment.
struct model_programs {
    std::string_view plain;
    std::string_view motion;
    std::span<const dynamic_uniform> dynamic{};
};

// Blends the scene color, keeps every other attachment and tests the depth without writing it.
[[nodiscard]] const frame_pipeline&
transparent_model_pipeline(pass_context& context, const model_programs& programs, gfx::pipeline_desc description,
                           gfx::blend_factor destination = gfx::blend_factor::inverse_source_alpha);
[[nodiscard]] gfx::framebuffer_handle model_framebuffer(pass_context& context);
[[nodiscard]] pass_access transparent_model_access(const pass_context& context, bool active);

} // namespace khaoz::render
