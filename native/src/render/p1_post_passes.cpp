#include "p1_recording_passes.hpp"

#include "p4_output_passes.hpp"
#include "renderer_state.hpp"

namespace khaoz::render {
namespace {

using enum frame_target;
using binding = gfx::resource_binding;

constexpr std::array host_color{recording_target{host}};

} // namespace

pass_access p1_blit::access(const pass_context& context) const {
    return {post_source_access(context.frame), host_color};
}

void p1_blit::prepare(pass_context& context) {
    pipeline_ = &context.pipeline({"post.blit", {}}, post_pipeline(context.host_outputs));
    const bool point = context.frame.quality.pixelated != 0;
    const auto& rigid = context.renderer.rigid;
    const auto sampler = point ? rigid.point_sampler() : rigid.linear_sampler();
    post_chain_targets chain{context};
    const auto source = chain.texture(final_post_source(context.frame));
    set_ = chain.resources().resource_set(
        "post.blit", pipeline_->layout(0),
        std::array{binding{source.id()}, binding{sampler.id()}, buffers_.blit.binding()}, chain.source_slot());
}

void p1_blit::record(record_context& context) {
    const auto& commands = context.commands;
    commands.set_framebuffer(context.host_target);
    commands.set_full_scissor();
    commands.clear_color(0, {0.0F, 0.0F, 0.0F, context.frame.images.final[0] != 0.0F ? 0.0F : 1.0F});
    fullscreen(commands, *pipeline_, set_);
    ++context.result.recorded_pass_count;
    ++context.result.recorded_draw_count;
}

} // namespace khaoz::render
