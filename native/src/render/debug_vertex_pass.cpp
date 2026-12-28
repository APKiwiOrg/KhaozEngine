#include "debug_vertex_pass.hpp"

#include "p1_recording_passes.hpp"
#include "p4_output_passes.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render {
namespace {

constexpr std::array host_color{recording_target{frame_target::host}};
constexpr std::array depth_targets{recording_target{frame_target::color}, recording_target{frame_target::depth}};
constexpr std::array ms_depth_targets{ms_scene_color, depth_targets[1]};
constexpr std::array vertex_streams{gfx::vertex_stream{sizeof(khaoz_render_line_vertex)}};
constexpr std::array vertex_attributes{
    gfx::vertex_attribute{0, offsetof(khaoz_render_line_vertex, position), gfx::vertex_format::float3},
    gfx::vertex_attribute{0, offsetof(khaoz_render_line_vertex, color), gfx::vertex_format::float4}};

} // namespace

debug_vertex_pass::debug_vertex_pass(debug_vertex_route route)
    : recording_pass(route == debug_vertex_route::depth_lines ? recording_slot::after_opaque
                                                              : recording_slot::display_lines,
                     timing_group::transparents),
      route_(route) {}

std::span<const std::byte> debug_vertex_pass::vertices(const packed_frame_images& images) const noexcept {
    return depth_tested() ? images.depth_lines : images.display_fills;
}

pass_access debug_vertex_pass::access(const pass_context& context) const {
    const bool active = !vertices(context.frame.images).empty();
    if (!depth_tested())
        return {host_color, host_color, active};
    const std::span targets = context.targets.layout().key().output.samples > 1 ? ms_depth_targets : depth_targets;
    return {targets, targets.first(1), active};
}

void debug_vertex_pass::prepare(pass_context& context) {
    auto& targets = context.targets;
    const auto& layout = targets.layout();
    auto outputs = depth_tested() ? frame_outputs{layout, std::array{frame_target::color}, true} : context.host_outputs;
    if (depth_tested()) {
        outputs.depth = gfx::depth_attachment{.format = layout.describe(frame_target::depth).format,
                                              .test = true,
                                              .comparison = gfx::compare::less_equal};
        framebuffer_ = targets.framebuffer(std::array{targets.attachment(frame_target::color)},
                                           targets.attachment(frame_target::depth));
    } else {
        framebuffer_ = context.host_target;
    }
    auto& color = outputs.colors.front();
    color.blend = true;
    color.source_color = color.source_alpha = gfx::blend_factor::source_alpha;
    color.destination_color = color.destination_alpha = gfx::blend_factor::inverse_source_alpha;
    gfx::pipeline_desc desc{.streams = vertex_streams,
                            .attributes = vertex_attributes,
                            .primitives = depth_tested() ? gfx::topology::line_list : gfx::topology::triangle_list,
                            .depth_clip = depth_tested()};
    outputs.apply(desc);
    pipeline_ = &context.pipeline({"effects.line", {}}, desc);

    vertices_.reserve(context, vertices(context.frame.images).size() / sizeof(khaoz_render_line_vertex));
    uniform_.reserve(context, 1);
    const auto name = depth_tested() ? "effects.depth-lines" : "display.fills";
    set_ = targets.resource_set(name, pipeline_->layout(0),
                                std::array{gfx::resource_binding{uniform_.buffer().id(), 0, sizeof(view_projection)}});
}

void debug_vertex_pass::record(record_context& context) {
    const auto& images = context.frame.images;
    const auto& commands = context.commands;
    const auto input = vertices(images);
    const auto matrix =
        depth_tested() ? std::span{images.model}.first<16>() : std::span{images.display_view_projection};
    upload(commands, vertices_.buffer(), input);
    upload(commands, uniform_.buffer(), matrix);
    commands.set_framebuffer(framebuffer_);
    bind(commands, *pipeline_, set_);
    commands.set_vertex_buffer(0, vertices_.buffer());
    commands.draw(static_cast<uint32_t>(input.size() / sizeof(khaoz_render_line_vertex)));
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
