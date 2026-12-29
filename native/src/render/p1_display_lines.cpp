#include "p1_recording_passes.hpp"

#include "renderer_state.hpp"

namespace khaoz::render {
namespace {

constexpr std::array host_color{recording_target{frame_target::host}};
constexpr std::array line_streams{gfx::vertex_stream{28}};
constexpr std::array<gfx::vertex_attribute, 2> line_attributes{
    {{0, 0, gfx::vertex_format::float3}, {0, 12, gfx::vertex_format::float4}}};

} // namespace

pass_access p1_lines::access(const pass_context& context) const {
    return {host_color, host_color, !context.frame.images.display_lines.empty()};
}

void p1_lines::prepare(pass_context& context) {
    auto outputs = context.host_outputs;
    auto& color = outputs.colors.front();
    color.blend = true;
    color.source_color = color.source_alpha = gfx::blend_factor::source_alpha;
    color.destination_color = color.destination_alpha = gfx::blend_factor::inverse_source_alpha;
    auto desc = post_pipeline(outputs);
    desc.streams = line_streams;
    desc.attributes = line_attributes;
    desc.primitives = gfx::topology::line_list;
    pipeline_ = &context.pipeline({"effects.line", {}}, desc);

    const auto gpu = context.renderer.gpu;
    uniform_.ensure(gpu);
    vertices_.ensure(gpu, static_cast<uint32_t>(context.frame.images.display_lines.size()));
    set_ = context.targets.resource_set("effects.line", pipeline_->layout(0), std::array{uniform_.binding()});
}

void p1_lines::record(record_context& context) {
    const auto& images = context.frame.images;
    const auto& commands = context.commands;
    upload(commands, vertices_.storage.borrow(), images.display_lines);
    upload(commands, uniform_.buffer(), images.display_view_projection);
    commands.set_framebuffer(context.host_target);
    bind(commands, *pipeline_, set_);
    commands.set_vertex_buffer(0, vertices_.storage.borrow());
    commands.draw(static_cast<uint32_t>(images.display_lines.size()));
    ++context.result.recorded_pass_count;
    ++context.result.recorded_draw_count;
    ++context.result.scene_draw_count;
}

void p1_lines::abandon() noexcept {
    uniform_.abandon();
    vertices_.storage.abandon();
}

} // namespace khaoz::render
