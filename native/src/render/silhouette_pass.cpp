#include "silhouette_pass.hpp"

#include "p1_recording_passes.hpp"
#include "renderer_state.hpp"
#include "transparent_model_pipeline.hpp"

#include <algorithm>

namespace khaoz::render {
namespace {

using binding = gfx::resource_binding;

constexpr std::array hull_slot{dynamic_uniform{0, 0}};
constexpr model_programs hull_programs{"outline.silhouette", "outline.silhouette-motion", hull_slot};
constexpr std::array hull_streams{gfx::vertex_stream{64}, gfx::vertex_stream{12}};
constexpr std::array<gfx::vertex_attribute, 2> hull_attributes{
    {{0, 0, gfx::vertex_format::float3}, {1, 0, gfx::vertex_format::float3}}};

} // namespace

pass_access silhouette_pass::access(const pass_context& context) const {
    const auto& assets = context.renderer.assets;
    const bool drawn = std::ranges::any_of(context.frame.images.silhouettes.meshes,
                                           [&](uint64_t key) { return assets.mesh_for_packet(key).has_value(); });
    return transparent_model_access(context, drawn);
}

void silhouette_pass::prepare(pass_context& context) {
    slots_.reserve(context, context.frame.images.silhouettes.slots.size());
    // Culling the front faces leaves the pushed out back faces, a rim around the model that wrote the depth.
    pipeline_ = &transparent_model_pipeline(context, hull_programs,
                                            {.streams = hull_streams,
                                             .attributes = hull_attributes,
                                             .cull = gfx::cull_mode::front,
                                             .winding = gfx::front_face::counter_clockwise});
    framebuffer_ = model_framebuffer(context);
    const auto& rigid = context.renderer.rigid;
    draw_set_ = context.targets.resource_set("outline.silhouette", pipeline_->layout(0),
                                             std::array{binding{slots_.buffer().id(), 0, silhouette_uniform_bytes}});
    interior_set_ = context.targets.resource_set(
        "outline.silhouette-interior", pipeline_->layout(1),
        std::array{binding{rigid.placeholder(14).id()}, binding{rigid.point_sampler().id()}});
}

void silhouette_pass::record(pass_context& context) {
    const auto& commands = context.commands;
    const auto& images = context.frame.images.silhouettes;
    upload(commands, slots_.buffer(), images.slots);
    commands.set_framebuffer(framebuffer_);
    for (uint32_t slot = 0; const auto key : images.meshes) {
        const auto offset = slot++ * static_cast<uint32_t>(sizeof(silhouette_slot));
        const auto mesh = context.renderer.assets.mesh_for_packet(key);
        if (!mesh)
            continue;
        pipeline_->bind(commands, std::array{gfx::graphics_set_binding{0, draw_set_, offset},
                                             gfx::graphics_set_binding{1, interior_set_}});
        commands.set_vertex_buffer(0, mesh->vertices);
        commands.set_vertex_buffer(1, mesh->outline_normals);
        commands.set_index_buffer(mesh->indices, mesh->index_format);
        commands.draw_indexed(mesh->index_count);
        ++context.result.recorded_draw_count;
        ++context.result.scene_draw_count;
    }
    ++context.result.recorded_pass_count;
}

} // namespace khaoz::render
