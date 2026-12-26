#include "debug_vertex_pass.hpp"

#include "p1_recording_passes.hpp"
#include "p4_output_passes.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render {
namespace {

constexpr std::array depth_targets{recording_target{frame_target::color}, recording_target{frame_target::depth}};
constexpr std::array ms_depth_targets{ms_scene_color, depth_targets[1]};
constexpr std::array vertex_streams{gfx::vertex_stream{sizeof(khaoz_render_line_vertex)}};
constexpr std::array vertex_attributes{
    gfx::vertex_attribute{0, offsetof(khaoz_render_line_vertex, position), gfx::vertex_format::float3},
    gfx::vertex_attribute{0, offsetof(khaoz_render_line_vertex, color), gfx::vertex_format::float4}};

} // namespace

pass_access debug_vertex_pass::access(const pass_context& context) const {
    const std::span targets = context.targets.layout().key().output.samples > 1 ? ms_depth_targets : depth_targets;
    return {targets, targets.first(1), !context.frame.images.depth_lines.empty()};
}

void debug_vertex_pass::prepare(pass_context& context) {
    auto& targets = context.targets;
    const auto& layout = targets.layout();
    frame_outputs outputs{layout, std::array{frame_target::color}, true};
    outputs.depth->test = true;
    outputs.depth->comparison = gfx::compare::less_equal;
    auto& color = outputs.colors.front();
    color.blend = true;
    color.source_color = color.source_alpha = gfx::blend_factor::source_alpha;
    color.destination_color = color.destination_alpha = gfx::blend_factor::inverse_source_alpha;
    gfx::pipeline_desc desc{
        .streams = vertex_streams, .attributes = vertex_attributes, .primitives = gfx::topology::line_list};
    outputs.apply(desc);
    pipeline_ = &context.pipeline({"effects.line", {}}, desc);

    vertices_.reserve(context, context.frame.images.depth_lines.size() / sizeof(khaoz_render_line_vertex));
    uniform_.reserve(context, 1);
    set_ = targets.resource_set("effects.depth-lines", pipeline_->layout(0),
                                std::array{gfx::resource_binding{uniform_.buffer().id(), 0, sizeof(view_projection)}});
    framebuffer_ = targets.framebuffer(std::array{targets.attachment(frame_target::color)},
                                       targets.attachment(frame_target::depth));
}

void debug_vertex_pass::record(pass_context& context) {
    const auto& images = context.frame.images;
    const auto& commands = context.commands;
    upload(commands, vertices_.buffer(), images.depth_lines);
    upload(commands, uniform_.buffer(), std::span{images.model}.first<16>());
    commands.set_framebuffer(framebuffer_);
    bind(commands, *pipeline_, set_);
    commands.set_vertex_buffer(0, vertices_.buffer());
    commands.draw(static_cast<uint32_t>(images.depth_lines.size() / sizeof(khaoz_render_line_vertex)));
    ++context.result.recorded_pass_count;
    ++context.result.recorded_draw_count;
    ++context.result.scene_draw_count;
}

void debug_vertex_pass::publish() noexcept {
    vertices_.publish();
    uniform_.publish();
}

void debug_vertex_pass::discard() noexcept {
    vertices_.discard();
    uniform_.discard();
}

void debug_vertex_pass::abandon() noexcept {
    vertices_.abandon();
    uniform_.abandon();
}

} // namespace khaoz::render
