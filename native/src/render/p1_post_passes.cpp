#include "p1_recording_passes.hpp"

#include "p4_output_passes.hpp"
#include "renderer_state.hpp"

namespace khaoz::render {
namespace {

using enum frame_target;
using binding = gfx::resource_binding;

constexpr std::array scene_color{recording_target{color}};
constexpr std::array tone_color{recording_target{ping_a}};
constexpr std::array edge_color{recording_target{ping_b}};
constexpr std::array edge_inputs{recording_target{ping_a}, recording_target{normal}, recording_target{depth_color}};
constexpr std::array ldr_edge_inputs{recording_target{color}, recording_target{normal}, recording_target{depth_color}};
constexpr std::array host_color{recording_target{host}};

bool outlined(const pass_context& context) { return (context.frame.post.flags & KHAOZ_RENDER_POST_OUTLINE) != 0; }

} // namespace

pass_access p1_tonemap::access(const pass_context& context) const {
    return {scene_color, tone_color, context.frame.images.has_tone};
}

void p1_tonemap::prepare(pass_context& context) {
    auto& targets = context.targets;
    const frame_outputs outputs{targets.layout(), std::array{ping_a}, false};
    pipeline_ = &context.pipeline({"post.tonemap", {}}, post_pipeline(outputs));
    framebuffer_ = targets.framebuffer(std::array{targets.attachment(ping_a)});
    const auto sampler = context.renderer.rigid.linear_sampler();
    set_ = targets.resource_set(
        "post.tonemap", pipeline_->layout(0),
        std::array{binding{targets.texture(color).id()}, binding{sampler.id()}, buffers_.tone.binding()});
}

void p1_tonemap::record(pass_context& context) {
    context.commands.set_framebuffer(framebuffer_);
    fullscreen(context.commands, *pipeline_, set_);
    ++context.result.recorded_pass_count;
    ++context.result.recorded_draw_count;
}

pass_access p1_edge::access(const pass_context& context) const {
    const bool hdr = context.frame.images.has_tone;
    return {hdr ? edge_inputs : ldr_edge_inputs, hdr ? edge_color : tone_color, outlined(context)};
}

void p1_edge::prepare(pass_context& context) {
    auto& targets = context.targets;
    const bool hdr = context.frame.images.has_tone;
    const auto destination = hdr ? ping_b : ping_a;
    const auto source = hdr ? ping_a : color;
    const frame_outputs outputs{targets.layout(), std::array{destination}, false};
    pipeline_ = &context.pipeline({"post.edge", {}}, post_pipeline(outputs));
    framebuffer_ = targets.framebuffer(std::array{targets.attachment(destination)});
    const auto sampler = context.renderer.rigid.point_sampler();
    set_ = targets.resource_set("post.edge", pipeline_->layout(0),
                                std::array{binding{targets.texture(source).id()}, binding{targets.texture(normal).id()},
                                           binding{targets.texture(depth_color).id()}, binding{sampler.id()},
                                           buffers_.edge.binding()});
}

void p1_edge::record(pass_context& context) {
    context.commands.set_framebuffer(framebuffer_);
    fullscreen(context.commands, *pipeline_, set_);
    ++context.result.recorded_pass_count;
    ++context.result.recorded_draw_count;
}

pass_access p1_blit::access(const pass_context& context) const {
    return {post_source_access(final_post_source(context.frame)), host_color};
}

void p1_blit::prepare(pass_context& context) {
    pipeline_ = &context.pipeline({"post.blit", {}}, post_pipeline(context.host_outputs));
    const bool point = context.frame.quality.pixelated != 0;
    const auto& rigid = context.renderer.rigid;
    const auto sampler = point ? rigid.point_sampler() : rigid.linear_sampler();
    const auto source = context.targets.texture(final_post_source(context.frame));
    set_ =
        context.targets.resource_set("post.blit", pipeline_->layout(0),
                                     std::array{binding{source.id()}, binding{sampler.id()}, buffers_.blit.binding()});
}

void p1_blit::record(pass_context& context) {
    const auto& commands = context.commands;
    commands.set_framebuffer(context.host_target);
    commands.set_full_scissor();
    commands.clear_color(0, {0.0F, 0.0F, 0.0F, context.frame.images.final[0] != 0.0F ? 0.0F : 1.0F});
    fullscreen(commands, *pipeline_, set_);
    ++context.result.recorded_pass_count;
    ++context.result.recorded_draw_count;
}

} // namespace khaoz::render
