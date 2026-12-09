#include "frame_output_signature.hpp"

#include <stdexcept>

namespace khaoz::render {

frame_target_layout::frame_target_layout(frame_target_key key)
    : key_(key), colors_{frame_target::color, frame_target::normal, frame_target::depth_color} {
    if (key.output.motion)
        colors_[color_count_++] = frame_target::motion;
    if (key.output.lit_visibility)
        colors_[color_count_++] = frame_target::lit_visibility;
    if (key.output.ambient)
        colors_[color_count_++] = frame_target::ambient;
}

gfx::texture_desc frame_target_layout::describe(frame_target target) const {
    using enum gfx::pixel_format;
    using enum gfx::texture_usage;

    constexpr auto sampled_target = sampled | render_target;
    const auto& [width, height, output] = key_;
    const auto attachment = [&](gfx::pixel_format format) {
        return gfx::texture_desc{.width = width,
                                 .height = height,
                                 .format = format,
                                 .usage = sampled_target,
                                 .sample_count = output.samples};
    };

    switch (target) {
    case frame_target::color:
        return attachment(output.color);
    case frame_target::normal:
        return attachment(rgba8_unorm);
    case frame_target::depth_color:
        return attachment(r32_float);
    case frame_target::depth:
        return {.width = width,
                .height = height,
                .format = output.depth,
                .usage = depth_stencil,
                .sample_count = output.samples};
    case frame_target::motion:
        return attachment(rg16_float);
    case frame_target::lit_visibility:
        return attachment(r8_unorm);
    case frame_target::ambient:
        return attachment(rgba16_float);
    case frame_target::ping_a:
    case frame_target::ping_b:
        return {width, height, output.color, sampled_target};
    default:
        throw std::invalid_argument("The target does not belong to the frame output layout");
    }
}

} // namespace khaoz::render
