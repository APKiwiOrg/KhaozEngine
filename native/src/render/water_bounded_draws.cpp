#include "water_bounded_draws.hpp"

#include "p1_recording_passes.hpp"
#include "renderer_state.hpp"
#include "water_images.hpp"

#include <array>

namespace khaoz::render {

void bounded_water_draws::bind(pass_context& context, gfx::layout_handle layout) {
    surfaces_.clear();
    for (uint32_t slot = 0; const auto key : queued(context).meshes) {
        const auto index = slot++;
        const auto mesh = context.renderer.assets.mesh_for_packet(key);
        if (!mesh || mesh->water_domain.resource == 0)
            continue;
        const std::array rows{gfx::resource_binding{transforms_.buffer().id(), 0, bounded_water_uniform_bytes},
                              mesh->water_domain};
        // A domain keeps the slot of its mesh, so its set outlives changes to the queue.
        const auto domain = context.targets.passes().resource_set("water.bounded-domain", layout, rows,
                                                                  static_cast<uint32_t>(mesh->token));
        surfaces_.push_back({index, domain, mesh->vertices, mesh->indices, mesh->index_count, mesh->index_format});
    }
}

void bounded_water_draws::upload_transforms(const pass_context& context) const {
    upload(context.commands, transforms_.buffer(), queued(context).transforms);
}

void bounded_water_draws::draw(pass_context& context, const frame_pipeline& pipeline, gfx::set_handle water,
                               uint32_t first_slot) const {
    const auto& commands = context.commands;
    for (const auto& surface : surfaces_) {
        const auto water_offset = (first_slot + surface.slot) * static_cast<uint32_t>(sizeof(water_slot));
        const auto transform_offset = surface.slot * static_cast<uint32_t>(sizeof(bounded_water_slot));
        pipeline.bind(commands, std::array{gfx::graphics_set_binding{0, water, water_offset},
                                           gfx::graphics_set_binding{1, surface.domain, transform_offset}});
        commands.set_vertex_buffer(0, surface.vertices);
        commands.set_index_buffer(surface.indices, surface.index_format);
        commands.draw_indexed(surface.index_count);
        ++context.result.recorded_draw_count;
        ++context.result.scene_draw_count;
    }
}

} // namespace khaoz::render
