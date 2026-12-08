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

void upload(const gfx::recorder& commands, gfx::buffer_handle destination, const auto& data) {
    commands.update_buffer(destination, 0, std::as_bytes(std::span{data}));
}

void fullscreen(const gfx::recorder& commands, const frame_pipeline& pipeline, gfx::set_handle bindings) {
    pipeline.bind(commands, bindings);
    commands.draw(3);
}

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

void frame_recording::ensure(renderer_state& renderer, const prepared_frame& frame) {
    const auto gpu = renderer.gpu;
    const auto uniform = [gpu](buffer& slot, uint32_t bytes) {
        if (slot.borrow().id() == 0)
            slot = gpu.create_buffer(bytes, gfx::buffer_usage::uniform);
        return gfx::resource_binding{slot.borrow().id(), 0, bytes};
    };
    const auto build = [&](frame_pipeline& pipeline, std::string_view id, const gfx::pipeline_desc& desc,
                           gfx::layout_handle layout = {}) {
        pipeline.ensure(gpu, renderer.programs, renderer.resources, id, desc, layout);
    };

    build(rigid_, "model.rigid", rigid_pipeline(), renderer.rigid.layout(renderer.programs));
    build(tone_, "post.tonemap", post_pipeline());
    build(edge_, "post.edge", post_pipeline());
    build(blit_, "post.blit", blit_pipeline(outputs_));
    const auto tone_binding = uniform(tone_uniform_, tone_bytes);
    const auto edge_binding = uniform(edge_uniform_, edge_bytes);
    const auto blit_binding = uniform(blit_uniform_, blit_bytes);

    if (frame.images.has_starfield && starfield_set_.borrow().id() == 0) {
        build(starfield_, "sky.starfield", starfield_pipeline());
        starfield_set_ = gpu.create_set(starfield_.layout(), std::array{uniform(starfield_uniform_, starfield_bytes)});
    }
    if (!frame.images.display_lines.empty() && line_set_.borrow().id() == 0) {
        auto line_outputs = outputs_;
        auto& color = line_outputs.colors.front();
        color.blend = true;
        color.source_color = color.source_alpha = gfx::blend_factor::source_alpha;
        color.destination_color = color.destination_alpha = gfx::blend_factor::inverse_source_alpha;
        build(lines_, "effects.line", line_pipeline(line_outputs));
        line_set_ = gpu.create_set(lines_.layout(), std::array{uniform(line_uniform_, line_uniform_bytes)});
    }

    const auto width = static_cast<uint32_t>(frame.view.internal_width);
    const auto height = static_cast<uint32_t>(frame.view.internal_height);
    if (!targets_ || !targets_->matches(width, height)) {
        const frame_target_bindings bindings{tone_.layout(),
                                             edge_.layout(),
                                             blit_.layout(),
                                             tone_binding,
                                             edge_binding,
                                             blit_binding,
                                             renderer.rigid.linear_sampler(),
                                             renderer.rigid.point_sampler()};
        // GPU command recordings retain captured targets and sets through submission completion.
        targets_ = std::make_unique<frame_targets>(gpu, width, height, bindings);
    }
    instance_vertices_.ensure(gpu, static_cast<uint32_t>(frame.images.rigid.images.size()));
    line_vertices_.ensure(gpu, static_cast<uint32_t>(frame.images.display_lines.size()));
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

khaoz_render_record_results frame_recording::record(renderer_state& renderer, const prepared_frame& frame,
                                                    gfx::command_handle list, gfx::framebuffer_handle target) {
    const gfx::recorder commands{renderer.gpu.borrow(), list};
    commands.require_recording();
    ensure(renderer, frame);

    const auto& images = frame.images;
    const bool outlined = (frame.post.flags & KHAOZ_RENDER_POST_OUTLINE) != 0;
    upload(commands, edge_uniform_.borrow(), images.edge);
    upload(commands, tone_uniform_.borrow(), images.tone);
    upload(commands, blit_uniform_.borrow(), images.final);
    if (!images.rigid.images.empty())
        upload(commands, instance_vertices_.storage.borrow(), images.rigid.images);

    commands.set_framebuffer(targets_->opaque());
    const auto& color = frame.post.clear_color;
    for (uint32_t attachment = 0; attachment < 3; ++attachment)
        commands.clear_color(attachment, {color[0], color[1], color[2], 0.0F});
    commands.clear_depth(1.0F);
    upload(commands, renderer.rigid.frame_uniform(), images.model);
    commands.set_pipeline(rigid_.pipeline());
    khaoz_render_record_results result{};
    result.recorded_pass_count = 1;
    result.culled_rigid_instance_count = images.rigid.culled_count;
    result.shadow_only_rigid_instance_count = images.rigid.shadow_only_count;
    result.visible_rigid_instance_count =
        frame.results.rigid_instance_count - images.rigid.culled_count - images.rigid.shadow_only_count;
    result.rigid_instance_upload_bytes = static_cast<uint32_t>(images.rigid.images.size() * sizeof(rigid_image));
    draw_rigid(renderer, commands, images.rigid, result);
    result.recorded_draw_count = result.scene_draw_count;

    if (images.has_starfield) {
        upload(commands, starfield_uniform_.borrow(), images.starfield);
        commands.set_framebuffer(targets_->color_depth());
        fullscreen(commands, starfield_, starfield_set_.borrow());
        ++result.recorded_pass_count;
        ++result.recorded_draw_count;
        ++result.scene_draw_count;
    }

    commands.set_framebuffer(targets_->ping_a());
    fullscreen(commands, tone_, targets_->tone());
    ++result.recorded_pass_count;
    ++result.recorded_draw_count;

    if (outlined) {
        commands.set_framebuffer(targets_->ping_b());
        fullscreen(commands, edge_, targets_->edge());
        ++result.recorded_pass_count;
        ++result.recorded_draw_count;
    }

    commands.set_framebuffer(target);
    commands.set_full_scissor();
    commands.clear_color(0, {0.0F, 0.0F, 0.0F, images.final[0] != 0.0F ? 0.0F : 1.0F});
    fullscreen(commands, blit_, targets_->blit(outlined, frame.quality.pixelated != 0));
    ++result.recorded_pass_count;
    ++result.recorded_draw_count;

    if (!images.display_lines.empty()) {
        upload(commands, line_vertices_.storage.borrow(), images.display_lines);
        upload(commands, line_uniform_.borrow(), images.display_view_projection);
        commands.set_framebuffer(target);
        lines_.bind(commands, line_set_.borrow());
        commands.set_vertex_buffer(0, line_vertices_.storage.borrow());
        commands.draw(static_cast<uint32_t>(images.display_lines.size()));
        ++result.recorded_pass_count;
        ++result.recorded_draw_count;
        ++result.scene_draw_count;
    }
    return result;
}

void frame_recording::abandon() noexcept {
    if (targets_)
        targets_->abandon();
    starfield_set_.abandon();
    line_set_.abandon();
    starfield_uniform_.abandon();
    tone_uniform_.abandon();
    edge_uniform_.abandon();
    blit_uniform_.abandon();
    line_uniform_.abandon();
    instance_vertices_.storage.abandon();
    line_vertices_.storage.abandon();
    rigid_.abandon();
    starfield_.abandon();
    tone_.abandon();
    edge_.abandon();
    blit_.abandon();
    lines_.abandon();
}

} // namespace khaoz::render
