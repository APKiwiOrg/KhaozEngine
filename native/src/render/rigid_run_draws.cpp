#include "rigid_run_draws.hpp"

#include "recording_meshes.hpp"

#include <algorithm>
#include <span>

namespace khaoz::render {

bool in_main_pass(const packed_rigid_instances& instances, const rigid_run& run) noexcept {
    const auto slots = std::span{instances.main_pass}.subspan(run.start, run.count);
    return std::ranges::any_of(slots, [](auto bit) { return bit != 0; });
}

void rigid_geometry_binding::bind(const gfx::recorder& commands, const recording_mesh& mesh) {
    if (vertex_.id() != mesh.vertices.id()) {
        commands.set_vertex_buffer(0, mesh.vertices);
        vertex_ = mesh.vertices;
    }
    if (index_.id() != mesh.indices.id() || format_ != mesh.index_format) {
        commands.set_index_buffer(mesh.indices, mesh.index_format);
        index_ = mesh.indices;
        format_ = mesh.index_format;
    }
}

uint32_t draw_main_pass(pass_context& context, const rigid_run& run, const recording_mesh& mesh) {
    const auto& commands = context.commands;
    auto& result = context.result;
    const auto visible = std::span{context.frame.images.rigid.main_pass}.subspan(run.start, run.count);
    uint32_t drawn = 0;
    uint32_t start = 0;
    while (start < run.count) {
        while (start < run.count && visible[start] == 0)
            ++start;
        uint32_t end = start;
        while (end < run.count && visible[end] != 0)
            ++end;
        if (start != end) {
            const auto count = end - start;
            commands.draw_indexed(mesh.index_count, count, 0, 0, run.start + start);
            ++result.scene_draw_count;
            ++result.recorded_draw_count;
            result.drawn_rigid_instance_count += count;
            result.rigid_triangle_count += uint64_t{mesh.index_count / 3U} * count;
            drawn += count;
        }
        start = end;
    }
    return drawn;
}

} // namespace khaoz::render
