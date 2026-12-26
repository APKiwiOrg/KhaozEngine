#include "fogged_effect_pass.hpp"

#include "beam_images.hpp"
#include "billboard_images.hpp"
#include "p1_recording_passes.hpp"
#include "renderer_state.hpp"
#include "trail_images.hpp"
#include "transparent_model_pipeline.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render {
namespace {

constexpr std::array host_color{recording_target{frame_target::host}};
constexpr std::array billboard_streams{gfx::vertex_stream{sizeof(billboard_vertex)}};
constexpr std::array billboard_attributes{
    gfx::vertex_attribute{0, offsetof(billboard_vertex, position), gfx::vertex_format::float3},
    gfx::vertex_attribute{0, offsetof(billboard_vertex, uv), gfx::vertex_format::float2},
    gfx::vertex_attribute{0, offsetof(billboard_vertex, color), gfx::vertex_format::float4}};

constexpr std::array beam_streams{gfx::vertex_stream{sizeof(beam_vertex)}};
constexpr std::array beam_attributes{
    gfx::vertex_attribute{0, offsetof(beam_vertex, position), gfx::vertex_format::float3},
    gfx::vertex_attribute{0, offsetof(beam_vertex, uv), gfx::vertex_format::float2},
    gfx::vertex_attribute{0, offsetof(beam_vertex, core), gfx::vertex_format::float4},
    gfx::vertex_attribute{0, offsetof(beam_vertex, glow), gfx::vertex_format::float4},
    gfx::vertex_attribute{0, offsetof(beam_vertex, shape), gfx::vertex_format::float4},
    gfx::vertex_attribute{0, offsetof(beam_vertex, animation), gfx::vertex_format::float4}};

constexpr std::array trail_streams{gfx::vertex_stream{sizeof(trail_vertex)}};
constexpr std::array trail_attributes{
    gfx::vertex_attribute{0, offsetof(trail_vertex, position), gfx::vertex_format::float3},
    gfx::vertex_attribute{0, offsetof(trail_vertex, uv), gfx::vertex_format::float3},
    gfx::vertex_attribute{0, offsetof(trail_vertex, color), gfx::vertex_format::float4}};

struct effect_pipeline {
    model_programs programs;
    std::span<const gfx::vertex_stream> streams;
    std::span<const gfx::vertex_attribute> attributes;
    uint32_t initial_vertices;
};

constexpr effect_pipeline effect_layout(effect_route route) noexcept {
    switch (route) {
    case effect_route::display_billboard:
        return {{"effects.billboard", {}}, billboard_streams, billboard_attributes, 256};
    case effect_route::beam:
        return {{"effects.beam", "effects.beam-motion"}, beam_streams, beam_attributes, 64};
    case effect_route::trail:
        return {{"effects.trail", "effects.trail-motion"}, trail_streams, trail_attributes, 64};
    }
    return {};
}

using effect_uniform = std::array<float, 20>;
constexpr staged_buffer_desc uniform_desc{sizeof(effect_uniform), 1, gfx::buffer_usage::uniform};
constexpr std::size_t additive_slot = 0;
constexpr std::size_t alpha_slot = 1;

std::size_t fog_slot(effect_route route, std::size_t blend, bool fog) noexcept {
    return route == effect_route::beam || fog ? blend : alpha_slot;
}

std::array<bool, 2> active_uniforms(effect_route route, uint32_t additive, uint32_t alpha, bool fog) noexcept {
    if (route == effect_route::beam)
        return {true, false};
    return {additive != 0 && fog, alpha != 0 || !fog};
}

} // namespace

fogged_effect_pass::fogged_effect_pass(effect_route route)
    : recording_pass(route == effect_route::display_billboard ? recording_slot::display_lines
                                                              : recording_slot::after_opaque,
                     timing_group::transparents),
      route_(route), vertices_({effect_layout(route).streams.front().stride, effect_layout(route).initial_vertices,
                                gfx::buffer_usage::vertex}),
      uniforms_{staged_buffer{uniform_desc}, staged_buffer{uniform_desc}} {}

fogged_effect_pass::batches fogged_effect_pass::vertices(const packed_frame_images& images) const noexcept {
    switch (route_) {
    case effect_route::display_billboard: {
        const auto& billboards = images.billboards;
        return {std::as_bytes(std::span{billboards.vertices}), static_cast<uint32_t>(billboards.additive_count),
                static_cast<uint32_t>(billboards.vertices.size() - billboards.additive_count)};
    }
    case effect_route::beam:
        return {std::as_bytes(std::span{images.beams.vertices}), static_cast<uint32_t>(images.beams.vertices.size()),
                0};
    case effect_route::trail: {
        const auto& trails = images.trails;
        return {std::as_bytes(std::span{trails.vertices}), static_cast<uint32_t>(trails.additive_count),
                static_cast<uint32_t>(trails.vertices.size() - trails.additive_count)};
    }
    }
    return {};
}

pass_access fogged_effect_pass::access(const pass_context& context) const {
    const bool active = !vertices(context.frame.images).vertex_bytes.empty();
    return route_ == effect_route::display_billboard ? pass_access{host_color, host_color, active}
                                                     : transparent_model_access(context, active);
}

void fogged_effect_pass::prepare(pass_context& context) {
    const auto& images = context.frame.images;
    const auto batch = vertices(images);
    const std::array counts{batch.additive, batch.alpha};
    vertices_.reserve(context, static_cast<std::size_t>(batch.additive) + batch.alpha);
    const bool display = route_ == effect_route::display_billboard;
    const auto layout = effect_layout(route_);
    framebuffer_ = display ? context.host_target : model_framebuffer(context);
    for (std::size_t blend = 0; blend < counts.size(); ++blend) {
        if (counts[blend] == 0)
            continue;
        const auto destination =
            blend == additive_slot ? gfx::blend_factor::one : gfx::blend_factor::inverse_source_alpha;
        gfx::pipeline_desc desc{.streams = layout.streams, .attributes = layout.attributes, .depth_clip = !display};
        if (!display) {
            pipelines_[blend] = &transparent_model_pipeline(context, layout.programs, desc, destination);
            continue;
        }
        auto outputs = context.host_outputs;
        auto& color = outputs.colors.front();
        color.blend = true;
        color.source_color = color.source_alpha = gfx::blend_factor::source_alpha;
        color.destination_color = color.destination_alpha = destination;
        outputs.apply(desc);
        pipelines_[blend] = &context.pipeline({layout.programs.plain, {}}, desc);
    }

    const auto active = active_uniforms(route_, batch.additive, batch.alpha, images.environment.has_atmosphere);
    for (std::size_t slot = 0; slot < active.size(); ++slot)
        if (active[slot])
            uniforms_[slot].reserve(context, 1);
}

void fogged_effect_pass::bind_shared_rows(pass_context& context) {
    using binding = gfx::resource_binding;
    const auto& images = context.frame.images;
    const auto batch = vertices(images);
    const std::array counts{batch.additive, batch.alpha};
    const auto atmosphere = context.renderer.rigid.atmosphere();
    for (std::size_t blend = 0; blend < counts.size(); ++blend) {
        if (counts[blend] == 0)
            continue;
        const auto uniform = uniforms_[fog_slot(route_, blend, images.environment.has_atmosphere)].buffer();
        const std::array bindings{binding{uniform.id(), 0, sizeof(effect_uniform)},
                                  binding{atmosphere.uniform.id(), 0, sizeof(atmosphere_uniform)},
                                  binding{atmosphere.sky_view.id()}, binding{atmosphere.sampler.id()}};
        sets_[blend] = context.targets.passes().resource_set(
            effect_layout(route_).programs.plain, pipelines_[blend]->layout(0), bindings, static_cast<uint32_t>(blend));
    }
}

void fogged_effect_pass::record(pass_context& context) {
    const auto& images = context.frame.images;
    const auto& commands = context.commands;
    const auto batch = vertices(images);
    const bool fog = images.environment.has_atmosphere;
    effect_uniform uniform{};
    if (route_ == effect_route::display_billboard)
        std::ranges::copy(images.display_view_projection, uniform.begin());
    else
        std::ranges::copy(std::span{images.model}.first<16>(), uniform.begin());

    const auto active = active_uniforms(route_, batch.additive, batch.alpha, fog);
    for (std::size_t slot = 0; slot < active.size(); ++slot) {
        if (!active[slot])
            continue;
        if (route_ == effect_route::beam) {
            uniform[16] = context.frame.view.effect_time_seconds;
            uniform[18] = fog ? 1.0F : 0.0F;
            uniform[19] = 1.0F;
        } else {
            uniform[16] = slot == additive_slot ? 1.0F : 0.0F;
            uniform[17] = fog ? 1.0F : 0.0F;
        }
        upload(commands, uniforms_[slot].buffer(), std::span{uniform});
    }
    upload(commands, vertices_.buffer(), batch.vertex_bytes);
    commands.set_framebuffer(framebuffer_);
    const std::array counts{batch.additive, batch.alpha};
    uint32_t first = 0;
    for (std::size_t blend = 0; blend < counts.size(); ++blend) {
        if (counts[blend] == 0)
            continue;
        bind(commands, *pipelines_[blend], sets_[blend]);
        commands.set_vertex_buffer(0, vertices_.buffer());
        commands.draw(counts[blend], 1, first);
        first += counts[blend];
        ++context.result.recorded_pass_count;
        ++context.result.recorded_draw_count;
        ++context.result.scene_draw_count;
    }
}

void fogged_effect_pass::publish() noexcept {
    vertices_.publish();
    for (auto& uniform : uniforms_)
        uniform.publish();
}

void fogged_effect_pass::discard() noexcept {
    vertices_.discard();
    for (auto& uniform : uniforms_)
        uniform.discard();
}

void fogged_effect_pass::abandon() noexcept {
    vertices_.abandon();
    for (auto& uniform : uniforms_)
        uniform.abandon();
}

} // namespace khaoz::render
