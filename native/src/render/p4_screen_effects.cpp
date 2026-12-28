#include "p4_screen_effects.hpp"

#include "renderer_state.hpp"

#include <algorithm>
#include <array>
#include <utility>

namespace khaoz::render {
namespace {

using binding = gfx::resource_binding;
using enum gfx::texture_usage;

constexpr std::array depth_input{recording_target{frame_target::depth_color}};
constexpr std::array field_output{recording_target{distortion_field}};
constexpr std::array sprite_stream{gfx::vertex_stream{sizeof(distortion_images::instance), 1}};
constexpr std::array<gfx::vertex_attribute, 3> sprite_attributes{
    {{0, 0, gfx::vertex_format::float4}, {0, 16, gfx::vertex_format::float4}, {0, 32, gfx::vertex_format::float4}}};
constexpr std::array field_color{gfx::color_attachment{.format = gfx::pixel_format::rg16_float,
                                                       .blend = true,
                                                       .destination_color = gfx::blend_factor::one,
                                                       .destination_alpha = gfx::blend_factor::one}};

constexpr recording_target frozen{std::string_view{"transition.snapshot"}};
constexpr std::array frozen_output{frozen};
constexpr std::array display{recording_target{frame_target::host}};
constexpr std::array crossfade_inputs{display.front(), frozen};

} // namespace

pass_access distortion_pass::access(const pass_context& context) const {
    if (context.frame.images.distortion.instances.empty())
        return {};
    return {depth_input, field_output};
}

void distortion_pass::prepare(pass_context& context) {
    const auto& images = context.frame.images.distortion;
    auto& targets = context.targets;
    if (images.instances.empty()) {
        targets.release_pass_texture(distortion_field);
        targets.release_resource_sets(distortion_field);
        return;
    }

    const gfx::pipeline_desc desc{
        .streams = sprite_stream, .attributes = sprite_attributes, .colors = field_color, .depth_clip = false};
    pipeline_ = &context.pipeline({distortion_field, {}}, desc);
    const auto gpu = context.renderer.gpu;
    uniform_.ensure(gpu);
    vertices_.ensure(gpu, static_cast<uint32_t>(images.instances.size()));
    const auto extent = [divisor = images.divisor](uint32_t value) { return std::max(1U, value / divisor); };
    const auto& key = targets.layout().key();
    const auto field = targets.pass_texture(distortion_field, {extent(key.width), extent(key.height),
                                                               gfx::pixel_format::rg16_float, render_target | sampled});
    framebuffer_ = targets.framebuffer(std::array{field});
    const auto depth = targets.texture(frame_target::depth_color);
    const auto point = context.renderer.rigid.point_sampler();
    set_ = targets.resource_set(distortion_field, pipeline_->layout(0),
                                std::array{uniform_.binding(), binding{depth.id()}, binding{point.id()}});
}

void distortion_pass::record(record_context& context) {
    const auto& images = context.frame.images.distortion;
    if (images.instances.empty())
        return;
    const auto& commands = context.commands;
    upload(commands, uniform_.buffer(), images.frame);
    upload(commands, vertices_.storage.borrow(), images.instances);
    commands.set_framebuffer(framebuffer_);
    commands.clear_color(0, {});
    bind(commands, *pipeline_, set_);
    commands.set_vertex_buffer(0, vertices_.storage.borrow());
    commands.draw(6, static_cast<uint32_t>(images.instances.size()));
    ++context.result.recorded_pass_count;
    ++context.result.recorded_draw_count;
    ++context.result.scene_draw_count;
}

void distortion_pass::abandon() noexcept {
    uniform_.abandon();
    vertices_.storage.abandon();
}

pass_access transition_snapshot::access(const pass_context& context) const {
    return context.frame.images.transition.next.frozen_valid ? pass_access{{}, frozen_output} : pass_access{};
}

void transition_snapshot::prepare(pass_context& context) {
    const auto& key = context.targets.layout().key();
    const gfx::texture_desc desc{key.width, key.height, key.output.color, render_target | sampled};
    discard();
    const bool stale = live_ && live_->description != desc;
    if (context.frame.images.transition.capture && (!live_ || stale))
        pending_ = std::make_unique<snapshot>(desc, context.renderer.gpu.create_texture(desc));
    replace_ = stale || pending_ != nullptr;
}

gfx::texture_handle transition_snapshot::texture() const noexcept {
    return (pending_ ? pending_ : live_)->image.borrow();
}

void transition_snapshot::record(record_context& context) {
    if (!context.frame.images.transition.capture)
        return;
    const auto& key = context.targets.layout().key();
    const gfx::texture_copy base_level{key.width, key.height};
    context.commands.copy_texture(context.targets.texture(frame_target::color), texture(), &base_level);
    ++context.result.recorded_pass_count;
}

void transition_snapshot::publish() noexcept {
    if (replace_)
        live_ = std::move(pending_);
    replace_ = false;
}

void transition_snapshot::discard() noexcept {
    pending_.reset();
    replace_ = false;
}

void transition_snapshot::abandon() noexcept {
    if (pending_)
        pending_->image.abandon();
    if (live_)
        live_->image.abandon();
}

pass_access transition_overlay::access(const pass_context& context) const {
    const auto& image = context.frame.images.transition;
    return {image.next.frozen_valid ? std::span<const recording_target>{crossfade_inputs} : display, display,
            image.draw};
}

void transition_overlay::prepare(pass_context& context) {
    auto outputs = context.host_outputs;
    auto& color = outputs.colors.front();
    color.blend = true;
    color.source_color = color.source_alpha = gfx::blend_factor::source_alpha;
    color.destination_color = color.destination_alpha = gfx::blend_factor::inverse_source_alpha;
    const bool crossfade = context.frame.images.transition.next.frozen_valid;
    const std::string_view program = crossfade ? "post.transitionCrossfade" : "post.transitionSolid";
    pipeline_ = &context.pipeline({program, {}}, post_pipeline(outputs));
    uniform_.ensure(context.renderer.gpu);
    const auto layout = pipeline_->layout(0);
    if (crossfade) {
        const auto sampler = context.renderer.rigid.linear_sampler();
        set_ = context.targets.resource_set(
            program, layout, std::array{binding{snapshot_.texture().id()}, binding{sampler.id()}, uniform_.binding()});
    } else {
        set_ = context.targets.resource_set(program, layout, std::array{uniform_.binding()});
    }
}

void transition_overlay::record(record_context& context) {
    upload(context.commands, uniform_.buffer(), context.frame.images.transition.uniform);
    context.commands.set_framebuffer(context.host_target);
    fullscreen(context.commands, *pipeline_, set_);
    ++context.result.recorded_pass_count;
    ++context.result.recorded_draw_count;
}

} // namespace khaoz::render
