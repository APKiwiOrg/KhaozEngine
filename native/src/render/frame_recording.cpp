#include "frame_recording.hpp"

#include "renderer_state.hpp"

#include <algorithm>
#include <stdexcept>

namespace khaoz::render {
namespace {

constexpr uint32_t starfield_bytes = sizeof(packed_frame_images::starfield);
constexpr uint32_t tone_bytes = sizeof(packed_frame_images::tone);
constexpr uint32_t edge_bytes = sizeof(packed_frame_images::edge);
constexpr uint32_t blit_bytes = sizeof(packed_frame_images::final);
constexpr uint32_t line_uniform_bytes = sizeof(packed_frame_images::display_view_projection);

} // namespace

void frame_recording::vertex_buffer::ensure(gfx::device gpu, uint32_t count) {
    if (count <= capacity)
        return;
    const uint32_t limit = UINT32_MAX / stride;
    if (count > limit)
        throw std::length_error("The vertex data exceeds the GPU buffer size limit");
    const auto grown = static_cast<uint32_t>(std::min(uint64_t{capacity} * 2, uint64_t{limit}));
    const auto next = std::max({count, minimum, grown});
    storage = gpu.create_buffer(next * stride, gfx::buffer_usage::vertex);
    capacity = next;
}

frame_recording::pass_resources frame_recording::ensure(renderer_state& renderer, const prepared_frame& frame) {
    const auto gpu = renderer.gpu;
    const auto uniform = [gpu](buffer& slot, uint32_t bytes) {
        if (slot.borrow().id() == 0)
            slot = gpu.create_buffer(bytes, gfx::buffer_usage::uniform);
        return gfx::resource_binding{slot.borrow().id(), 0, bytes};
    };

    const frame_target_key key{
        static_cast<uint32_t>(frame.view.internal_width), static_cast<uint32_t>(frame.view.internal_height), {}};
    const frame_target_layout layout{key};
    const auto build = [&](std::string_view id, const gfx::pipeline_desc& desc,
                           gfx::layout_handle set_zero = {}) -> const frame_pipeline& {
        return pipelines_.ensure(gpu, renderer.programs, renderer.resources, {id, {}, key.output}, desc, set_zero);
    };

    const frame_outputs opaque{layout, layout.opaque_colors(), true};
    const frame_outputs post{layout, std::array{frame_target::ping_a}, false};
    const auto& rigid = build("model.rigid", rigid_pipeline(opaque), renderer.rigid.layout(renderer.programs));
    const auto& tone = build("post.tonemap", post_pipeline(post));
    const auto& edge = build("post.edge", post_pipeline(post));
    const auto& blit = build("post.blit", post_pipeline(outputs_));
    const auto tone_binding = uniform(tone_uniform_, tone_bytes);
    const auto edge_binding = uniform(edge_uniform_, edge_bytes);
    const auto blit_binding = uniform(blit_uniform_, blit_bytes);

    const frame_pipeline* starfield = nullptr;
    if (frame.images.has_starfield) {
        const frame_outputs color_depth{layout, std::array{frame_target::color}, true};
        starfield = &build("sky.starfield", starfield_pipeline(color_depth));
        if (starfield_set_.borrow().id() == 0)
            starfield_set_ =
                gpu.create_set(starfield->layout(0), std::array{uniform(starfield_uniform_, starfield_bytes)});
    }
    const frame_pipeline* lines = nullptr;
    if (!frame.images.display_lines.empty()) {
        auto line_outputs = outputs_;
        auto& color = line_outputs.colors.front();
        color.blend = true;
        color.source_color = color.source_alpha = gfx::blend_factor::source_alpha;
        color.destination_color = color.destination_alpha = gfx::blend_factor::inverse_source_alpha;
        lines = &build("effects.line", line_pipeline(line_outputs));
        if (line_set_.borrow().id() == 0)
            line_set_ = gpu.create_set(lines->layout(0), std::array{uniform(line_uniform_, line_uniform_bytes)});
    }

    const frame_target_bindings bindings{tone.layout(0),
                                         edge.layout(0),
                                         blit.layout(0),
                                         tone_binding,
                                         edge_binding,
                                         blit_binding,
                                         renderer.rigid.linear_sampler(),
                                         renderer.rigid.point_sampler()};
    const auto& targets = targets_.ensure(gpu, key, bindings);
    renderer.assets.ensure_material_sets(targets.generation());
    instance_vertices_.ensure(gpu, static_cast<uint32_t>(frame.images.rigid.images.size()));
    line_vertices_.ensure(gpu, static_cast<uint32_t>(frame.images.display_lines.size()));
    return {targets, rigid, tone, edge, blit, starfield, lines};
}

void frame_recording::draw_rigid(const renderer_state& renderer, const gfx::recorder& commands,
                                 const packed_rigid_instances& instances, khaoz_render_record_results& result) const {
    for (const auto& run : instances.runs) {
        if (run.count == 0)
            continue;
        const auto mesh = renderer.assets.mesh_for_packet(run.mesh_key);
        if (!mesh)
            continue;
        const auto visible = std::span{instances.main_pass}.subspan(run.start, run.count);
        if (std::ranges::none_of(visible, [](auto bit) { return bit != 0; }))
            continue;
        commands.set_resource_set(0, mesh->material_set);
        commands.set_vertex_buffer(0, mesh->vertices);
        commands.set_vertex_buffer(1, instance_vertices_.storage.borrow());
        commands.set_index_buffer(mesh->indices, mesh->index_format);
        uint32_t start = 0;
        while (start < run.count) {
            while (start < run.count && visible[start] == 0)
                ++start;
            uint32_t end = start;
            while (end < run.count && visible[end] != 0)
                ++end;
            if (start != end) {
                const auto count = end - start;
                commands.draw_indexed(mesh->index_count, count, 0, 0, run.start + start);
                ++result.scene_draw_count;
                result.drawn_rigid_instance_count += count;
                result.rigid_triangle_count += uint64_t{mesh->index_count / 3U} * count;
            }
            start = end;
        }
    }
}

void frame_recording::abandon() noexcept {
    targets_.abandon();
    starfield_set_.abandon();
    line_set_.abandon();
    starfield_uniform_.abandon();
    tone_uniform_.abandon();
    edge_uniform_.abandon();
    blit_uniform_.abandon();
    line_uniform_.abandon();
    instance_vertices_.storage.abandon();
    line_vertices_.storage.abandon();
    pipelines_.abandon();
}

} // namespace khaoz::render
