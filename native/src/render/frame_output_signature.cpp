#include "frame_output_signature.hpp"

#include <algorithm>
#include <bit>
#include <stdexcept>

namespace khaoz::render {

std::string_view frame_output_signature::model_variant() const noexcept {
    if (lit_visibility) {
        if (ambient)
            return motion ? "visibility4-ambient5" : "visibility3-ambient4";
        return motion ? "visibility4" : "visibility3";
    }
    if (ambient)
        return motion ? "ambient4" : "ambient3";
    return {};
}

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
    return describe(target, key_.output.samples);
}

gfx::texture_desc frame_target_layout::describe_resolved(frame_target target) const {
    return describe(target, target == frame_target::depth ? key_.output.samples : 1U);
}

gfx::texture_desc frame_target_layout::describe(frame_target target, uint32_t samples) const {
    using enum gfx::pixel_format;
    using enum gfx::texture_usage;

    constexpr auto sampled_target = sampled | render_target;
    const auto width = key_.width;
    const auto height = key_.height;
    const auto& output = key_.output;
    const auto attachment = [&](gfx::pixel_format format, uint32_t count, bool blit_source = false) {
        const auto mips = count == 1 && blit_source && key_.mip_downsample
                              ? static_cast<uint32_t>(std::bit_width(std::max(width, height)))
                              : 1U;
        const auto usage = count > 1 ? render_target : sampled_target;
        return gfx::texture_desc{.width = width,
                                 .height = height,
                                 .format = format,
                                 .usage = mips > 1 ? usage | generate_mipmaps : usage,
                                 .mip_levels = mips,
                                 .sample_count = count};
    };

    switch (target) {
    case frame_target::color:
        return attachment(output.color, samples, true);
    case frame_target::normal:
        return attachment(rgba8_unorm, samples);
    case frame_target::depth_color:
        return attachment(r32_float, samples);
    case frame_target::depth:
        return {.width = width,
                .height = height,
                .format = output.depth,
                .usage = depth_stencil,
                .sample_count = output.samples};
    case frame_target::motion:
        return attachment(rg16_float, samples);
    case frame_target::lit_visibility:
        return attachment(r8_unorm, samples);
    case frame_target::ambient:
        return attachment(rgba16_float, samples);
    case frame_target::ping_a:
    case frame_target::ping_b:
        return attachment(output.color, 1, true);
    default:
        throw std::invalid_argument("The target does not belong to the frame output layout");
    }
}

} // namespace khaoz::render
