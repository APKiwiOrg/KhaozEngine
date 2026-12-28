#include "overlay_mesh_pass.hpp"

#include "p1_recording_passes.hpp"
#include "renderer_state.hpp"
#include "rigid_vertex_layout.hpp"
#include "transparent_model_pipeline.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <span>

namespace khaoz::render {
namespace {

constexpr std::array matrix_binding{dynamic_uniform{0, 0}};
constexpr model_programs programs{"effects.overlay-mesh", "effects.overlay-mesh-motion", matrix_binding};

} // namespace

pass_access overlay_mesh_pass::access(const pass_context& context) const {
    const auto& assets = context.renderer.assets;
    const bool has_draw = std::ranges::any_of(context.frame.images.overlays.meshes,
                                              [&](uint64_t key) { return assets.mesh_for_packet(key).has_value(); });
    return transparent_model_access(context, has_draw);
}

void overlay_mesh_pass::prepare(pass_context& context) {
    slots_.reserve(context, context.frame.images.overlays.slots.size());
    pipeline_ = &transparent_model_pipeline(
        context, programs,
        {.streams = std::span{rigid_streams}.first<1>(), .attributes = std::span{rigid_attributes}.first<5>()});
    framebuffer_ = model_framebuffer(context);
    set_ = context.targets.passes().resource_set(
        programs.plain, pipeline_->layout(0),
        std::array{gfx::resource_binding{slots_.buffer().id(), 0, overlay_mesh_payload}});
}

void overlay_mesh_pass::record(record_context& context) {
    const auto& commands = context.commands;
    const auto& images = context.frame.images.overlays;
    upload(commands, slots_.buffer(), images.slots);
    commands.set_framebuffer(framebuffer_);
    for (uint32_t slot = 0; const auto key : images.meshes) {
        const auto offset = slot++ * static_cast<uint32_t>(sizeof(overlay_mesh_slot));
        const auto mesh = context.renderer.assets.mesh_for_packet(key);
        if (!mesh)
            continue;
        pipeline_->bind(commands, std::array{gfx::graphics_set_binding{0, set_, offset}});
        commands.set_vertex_buffer(0, mesh->vertices);
        commands.set_index_buffer(mesh->indices, mesh->index_format);
        commands.draw_indexed(mesh->index_count);
        ++context.result.recorded_draw_count;
        ++context.result.scene_draw_count;
    }
    ++context.result.recorded_pass_count;
}

} // namespace khaoz::render
