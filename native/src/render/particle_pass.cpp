#include "particle_pass.hpp"

#include "p1_recording_passes.hpp"
#include "p4_environment_passes.hpp"
#include "p4_output_passes.hpp"
#include "renderer_state.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <string_view>

namespace khaoz::render {
namespace {

using binding = gfx::resource_binding;
using enum frame_target;

constexpr std::string_view program = "effects.particle";
constexpr std::string_view neutral_atlas = "particle.neutral-atlas";
constexpr std::string_view neutral_motion = "particle.neutral-motion";
constexpr std::array particle_targets{recording_target{color}, recording_target{depth}, recording_target{depth_color},
                                      atmosphere_sky_view_target[0]};
constexpr std::array ms_particle_targets{ms_scene_color, particle_targets[1], particle_targets[2], particle_targets[3]};
constexpr std::array streams{gfx::vertex_stream{sizeof(particle_images::instance), 1}};
constexpr std::array attributes{
    gfx::vertex_attribute{0, 0, gfx::vertex_format::float4},  gfx::vertex_attribute{0, 16, gfx::vertex_format::float4},
    gfx::vertex_attribute{0, 32, gfx::vertex_format::float4}, gfx::vertex_attribute{0, 48, gfx::vertex_format::float4},
    gfx::vertex_attribute{0, 64, gfx::vertex_format::float4}, gfx::vertex_attribute{0, 80, gfx::vertex_format::float4}};

gfx::texture_handle ensure_texel(pass_context& context, std::string_view name, std::array<uint8_t, 4> rgba) {
    auto& passes = context.targets.passes();
    if (passes.holds(name))
        return passes.image(name);
    const auto texel = passes.ensure_image(name, {1, 1, gfx::pixel_format::rgba8_unorm, gfx::texture_usage::sampled});
    context.renderer.gpu.upload_texture(texel, {1, 1}, std::as_bytes(std::span{rgba}));
    return texel;
}

} // namespace

pass_access particle_pass::access(const pass_context& context) const {
    if (context.frame.images.particles.instances.empty())
        return {.active = false};
    const std::span targets =
        context.targets.layout().key().output.samples > 1 ? ms_particle_targets : particle_targets;
    return {targets.first(context.frame.images.environment.has_atmosphere ? targets.size() : targets.size() - 1),
            targets.first(1)};
}

void particle_pass::prepare(pass_context& context) {
    auto& targets = context.targets;
    const auto& layout = targets.layout();
    frame_outputs outputs{layout, std::array{color}, true};
    auto& surface = outputs.colors.front();
    surface.blend = true;
    surface.source_color = surface.source_alpha = gfx::blend_factor::one;
    surface.destination_color = surface.destination_alpha = gfx::blend_factor::inverse_source_alpha;
    outputs.depth = gfx::depth_attachment{
        .format = layout.describe(depth).format, .test = true, .comparison = gfx::compare::less_equal};
    gfx::pipeline_desc desc{.streams = streams, .attributes = attributes, .depth_clip = false};
    outputs.apply(desc);
    pipeline_ = &context.pipeline({program, {}}, desc);
    framebuffer_ = targets.framebuffer(std::array{targets.attachment(color)}, targets.attachment(depth));
    instances_.reserve(context, context.frame.images.particles.instances.size());
    uniform_.reserve(context, 1);
    (void)ensure_texel(context, neutral_atlas, {255, 255, 255, 255});
    (void)ensure_texel(context, neutral_motion, {128, 128, 0, 255});
}

void particle_pass::bind_shared_rows(pass_context& context) {
    const auto& rigid = context.renderer.rigid;
    const auto atmosphere = rigid.atmosphere();
    auto& passes = context.targets.passes();
    const std::array bindings{binding{uniform_.buffer().id(), 0, sizeof(particle_images::frame)},
                              binding{context.targets.texture(depth_color).id()},
                              binding{rigid.point_sampler().id()},
                              binding{passes.image(neutral_motion).id()},
                              binding{passes.image(neutral_atlas).id()},
                              binding{rigid.linear_sampler().id()},
                              binding{atmosphere.uniform.id(), 0, sizeof(atmosphere_uniform)},
                              binding{atmosphere.sky_view.id()},
                              binding{atmosphere.sampler.id()}};
    set_ = passes.resource_set(program, pipeline_->layout(0), bindings);
}

void particle_pass::record(pass_context& context) {
    const auto& particles = context.frame.images.particles;
    const auto& commands = context.commands;
    upload(commands, instances_.buffer(), particles.instances);
    upload(commands, uniform_.buffer(), particles.frame);
    commands.set_framebuffer(framebuffer_);
    bind(commands, *pipeline_, set_);
    commands.set_vertex_buffer(0, instances_.buffer());
    commands.draw(6, static_cast<uint32_t>(particles.instances.size()));
    ++context.result.recorded_pass_count;
    ++context.result.recorded_draw_count;
    ++context.result.scene_draw_count;
}

void particle_pass::publish() noexcept {
    instances_.publish();
    uniform_.publish();
}

void particle_pass::discard() noexcept {
    instances_.discard();
    uniform_.discard();
}

void particle_pass::abandon() noexcept {
    instances_.abandon();
    uniform_.abandon();
}

} // namespace khaoz::render
