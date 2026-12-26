#include "fogged_effect_pass.hpp"

#include "billboard_images.hpp"
#include "p1_recording_passes.hpp"
#include "renderer_state.hpp"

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

using effect_uniform = std::array<float, 20>;
constexpr staged_buffer_desc uniform_desc{sizeof(effect_uniform), 1, gfx::buffer_usage::uniform};
constexpr std::size_t additive_slot = 0;
constexpr std::size_t alpha_slot = 1;

std::size_t fog_slot(std::size_t blend, bool fog) noexcept { return fog ? blend : alpha_slot; }

} // namespace

fogged_effect_pass::fogged_effect_pass(effect_route route)
    : recording_pass(recording_slot::display_lines), route_(route),
      vertices_({sizeof(billboard_vertex), 256, gfx::buffer_usage::vertex}),
      uniforms_{staged_buffer{uniform_desc}, staged_buffer{uniform_desc}} {}

fogged_effect_pass::batches fogged_effect_pass::vertices(const packed_frame_images& images) const noexcept {
    switch (route_) {
    case effect_route::display_billboard: {
        const auto& billboards = images.billboards;
        return {std::as_bytes(std::span{billboards.vertices}), static_cast<uint32_t>(billboards.additive_count),
                static_cast<uint32_t>(billboards.vertices.size() - billboards.additive_count)};
    }
    }
    return {};
}

pass_access fogged_effect_pass::access(const pass_context& context) const {
    return {host_color, host_color, !vertices(context.frame.images).vertex_bytes.empty()};
}

void fogged_effect_pass::prepare(pass_context& context) {
    const auto& images = context.frame.images;
    const auto batch = vertices(images);
    const std::array counts{batch.additive, batch.alpha};
    vertices_.reserve(context, static_cast<std::size_t>(batch.additive) + batch.alpha);
    framebuffer_ = context.host_target;
    for (std::size_t blend = 0; blend < counts.size(); ++blend) {
        if (counts[blend] == 0)
            continue;
        const auto destination =
            blend == additive_slot ? gfx::blend_factor::one : gfx::blend_factor::inverse_source_alpha;
        auto outputs = context.host_outputs;
        auto& color = outputs.colors.front();
        color.blend = true;
        color.source_color = color.source_alpha = gfx::blend_factor::source_alpha;
        color.destination_color = color.destination_alpha = destination;
        gfx::pipeline_desc desc{.streams = billboard_streams, .attributes = billboard_attributes, .depth_clip = false};
        outputs.apply(desc);
        pipelines_[blend] = &context.pipeline({"effects.billboard", {}}, desc);
    }

    const bool fog = images.environment.has_atmosphere;
    if (batch.additive != 0 && fog)
        uniforms_[additive_slot].reserve(context, 1);
    if (batch.alpha != 0 || !fog)
        uniforms_[alpha_slot].reserve(context, 1);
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
        const auto uniform = uniforms_[fog_slot(blend, images.environment.has_atmosphere)].buffer();
        const std::array bindings{binding{uniform.id(), 0, sizeof(effect_uniform)},
                                  binding{atmosphere.uniform.id(), 0, sizeof(atmosphere_uniform)},
                                  binding{atmosphere.sky_view.id()}, binding{atmosphere.sampler.id()}};
        sets_[blend] = context.targets.passes().resource_set("effects.billboard", pipelines_[blend]->layout(0),
                                                             bindings, static_cast<uint32_t>(blend));
    }
}

void fogged_effect_pass::record(pass_context& context) {
    const auto& images = context.frame.images;
    const auto& commands = context.commands;
    const auto batch = vertices(images);
    const bool fog = images.environment.has_atmosphere;
    effect_uniform uniform{};
    std::ranges::copy(images.display_view_projection, uniform.begin());
    uniform[17] = fog ? 1.0F : 0.0F;
    if (batch.alpha != 0 || !fog)
        upload(commands, uniforms_[alpha_slot].buffer(), std::span{uniform});
    if (batch.additive != 0 && fog) {
        uniform[16] = 1.0F;
        upload(commands, uniforms_[additive_slot].buffer(), std::span{uniform});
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
