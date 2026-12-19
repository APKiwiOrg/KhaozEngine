#include "p4_output_passes.hpp"

namespace khaoz::render {
namespace {

using enum frame_target;

constexpr std::array color_read{ms_scene_color};
constexpr std::array depth_normal_read{ms_scene_depth_color, ms_scene_normal};
constexpr std::array color_write{recording_target{color}};
constexpr std::array depth_normal_write{recording_target{depth_color}, recording_target{normal}};
constexpr std::array ping_a_access{recording_target{ping_a}};
constexpr std::array ping_b_access{recording_target{ping_b}};

} // namespace

pass_access p4_scene_resolve::access(const pass_context& context) const {
    const bool multisampled = context.targets.layout().key().output.samples > 1;
    if (stage_ == scene_resolve_stage::color)
        return {color_read, color_write, multisampled};
    return {depth_normal_read, depth_normal_write, multisampled};
}

void p4_scene_resolve::record(pass_context& context) {
    const auto resolve = [&](frame_target kind) {
        context.commands.resolve_texture(context.targets.attachment(kind), context.targets.texture(kind),
                                         gfx::resolve_source_store::discard);
    };
    if (stage_ == scene_resolve_stage::color) {
        resolve(color);
    } else {
        resolve(depth_color);
        resolve(normal);
    }
    ++context.result.recorded_pass_count;
}

frame_target final_post_source(const prepared_frame& frame) noexcept {
    const bool outline = (frame.post.flags & KHAOZ_RENDER_POST_OUTLINE) != 0;
    if (frame.images.has_tone && outline)
        return ping_b;
    return frame.images.has_tone || outline ? ping_a : color;
}

std::span<const recording_target> post_source_access(frame_target source) noexcept {
    if (source == ping_a)
        return ping_a_access;
    if (source == ping_b)
        return ping_b_access;
    return color_write;
}

pass_access p4_downsample::access(const pass_context& context) const {
    const auto source = final_post_source(context.frame);
    const auto targets = post_source_access(source);
    return {targets, targets, context.targets.layout().describe_resolved(source).mip_levels > 1};
}

void p4_downsample::record(pass_context& context) {
    context.commands.generate_mipmaps(context.targets.texture(final_post_source(context.frame)));
    ++context.result.recorded_pass_count;
}

} // namespace khaoz::render
