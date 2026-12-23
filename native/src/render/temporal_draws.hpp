#pragma once

#include "p1_recording_passes.hpp"

#include <algorithm>

namespace khaoz::render {

template <std::size_t Count>
constexpr std::array<gfx::color_attachment, Count>
color_attachments(const std::array<gfx::pixel_format, Count>& formats) {
    std::array<gfx::color_attachment, Count> colors{};
    std::ranges::transform(formats, colors.begin(), [](auto format) { return gfx::color_attachment{format}; });
    return colors;
}

inline gfx::pipeline_desc fullscreen_pipeline(std::span<const gfx::color_attachment> colors) {
    return {.colors = colors, .depth_clip = false};
}

// One fullscreen draw into its own target, with the sets of slot 0 and up. An empty handle ends them.
struct temporal_draw {
    const frame_pipeline* pipeline{};
    gfx::framebuffer_handle target;
    std::array<gfx::set_handle, 3> sets;

    void record(pass_context& context) const {
        std::array<gfx::graphics_set_binding, 3> bound{};
        std::size_t count = 0;
        for (const auto set : sets)
            if (set.id() != 0) {
                bound[count] = {static_cast<uint32_t>(count), set};
                ++count;
            }
        context.commands.set_framebuffer(target);
        pipeline->bind(context.commands, std::span{bound}.first(count));
        context.commands.draw(3);
        ++context.result.recorded_pass_count;
        ++context.result.recorded_draw_count;
    }
};

} // namespace khaoz::render
