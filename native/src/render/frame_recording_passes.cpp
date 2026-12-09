#include "frame_recording.hpp"

#include "recording_slots.hpp"
#include "renderer_state.hpp"

namespace khaoz::render {
namespace {

void upload(const gfx::recorder& commands, gfx::buffer_handle destination, const auto& data) {
    commands.update_buffer(destination, 0, std::as_bytes(std::span{data}));
}

void bind(const gfx::recorder& commands, const frame_pipeline& pipeline, gfx::set_handle set) {
    pipeline.bind(commands, std::array{gfx::graphics_set_binding{0, set}});
}

void fullscreen(const gfx::recorder& commands, const frame_pipeline& pipeline, gfx::set_handle set) {
    bind(commands, pipeline, set);
    commands.draw(3);
}

} // namespace

struct frame_recording::pass_context {
    frame_recording& recording;
    const renderer_state& renderer;
    const prepared_frame& frame;
    const gfx::recorder& commands;
    gfx::framebuffer_handle host_target;
    pass_resources resources;
    bool outlined;
    khaoz_render_record_results result{};

    void upload_frame();
    void rigid();
    void starfield();
    void tonemap();
    void edge();
    void blit();
    void lines();
};

void frame_recording::pass_context::upload_frame() {
    const auto& images = frame.images;
    upload(commands, recording.edge_uniform_.borrow(), images.edge);
    upload(commands, recording.tone_uniform_.borrow(), images.tone);
    upload(commands, recording.blit_uniform_.borrow(), images.final);
    if (!images.rigid.images.empty())
        upload(commands, recording.instance_vertices_.storage.borrow(), images.rigid.images);
}

void frame_recording::pass_context::rigid() {
    const auto& images = frame.images;
    commands.set_framebuffer(resources.targets.opaque());
    const auto& color = frame.post.clear_color;
    const auto attachment_count = resources.targets.layout().opaque_colors().size();
    for (uint32_t attachment = 0; attachment < attachment_count; ++attachment)
        commands.clear_color(attachment, {color[0], color[1], color[2], 0.0F});
    commands.clear_depth(1.0F);
    upload(commands, renderer.rigid.frame_uniform(), images.model);
    commands.set_pipeline(resources.rigid.pipeline());
    ++result.recorded_pass_count;
    result.culled_rigid_instance_count = images.rigid.culled_count;
    result.shadow_only_rigid_instance_count = images.rigid.shadow_only_count;
    result.visible_rigid_instance_count =
        frame.results.rigid_instance_count - images.rigid.culled_count - images.rigid.shadow_only_count;
    result.rigid_instance_upload_bytes = static_cast<uint32_t>(images.rigid.images.size() * sizeof(rigid_image));
    recording.draw_rigid(renderer, commands, images.rigid, result);
    result.recorded_draw_count = result.scene_draw_count;
}

void frame_recording::pass_context::starfield() {
    upload(commands, recording.starfield_uniform_.borrow(), frame.images.starfield);
    commands.set_framebuffer(resources.targets.color_depth());
    fullscreen(commands, *resources.starfield, recording.starfield_set_.borrow());
    ++result.recorded_pass_count;
    ++result.recorded_draw_count;
    ++result.scene_draw_count;
}

void frame_recording::pass_context::tonemap() {
    commands.set_framebuffer(resources.targets.ping_a());
    fullscreen(commands, resources.tone, resources.targets.tone());
    ++result.recorded_pass_count;
    ++result.recorded_draw_count;
}

void frame_recording::pass_context::edge() {
    commands.set_framebuffer(resources.targets.ping_b());
    fullscreen(commands, resources.edge, resources.targets.edge());
    ++result.recorded_pass_count;
    ++result.recorded_draw_count;
}

void frame_recording::pass_context::blit() {
    commands.set_framebuffer(host_target);
    commands.set_full_scissor();
    commands.clear_color(0, {0.0F, 0.0F, 0.0F, frame.images.final[0] != 0.0F ? 0.0F : 1.0F});
    fullscreen(commands, resources.blit, resources.targets.blit(outlined, frame.quality.pixelated != 0));
    ++result.recorded_pass_count;
    ++result.recorded_draw_count;
}

void frame_recording::pass_context::lines() {
    const auto& images = frame.images;
    upload(commands, recording.line_vertices_.storage.borrow(), images.display_lines);
    upload(commands, recording.line_uniform_.borrow(), images.display_view_projection);
    commands.set_framebuffer(host_target);
    bind(commands, *resources.lines, recording.line_set_.borrow());
    commands.set_vertex_buffer(0, recording.line_vertices_.storage.borrow());
    commands.draw(static_cast<uint32_t>(images.display_lines.size()));
    ++result.recorded_pass_count;
    ++result.recorded_draw_count;
    ++result.scene_draw_count;
}

khaoz_render_record_results frame_recording::record(renderer_state& renderer, const prepared_frame& frame,
                                                    gfx::command_handle list, gfx::framebuffer_handle target) {
    const gfx::recorder commands{renderer.gpu.borrow(), list};
    commands.require_recording();
    const auto resources = ensure(renderer, frame);
    const bool outlined = (frame.post.flags & KHAOZ_RENDER_POST_OUTLINE) != 0;

    using enum frame_target;
    using pass = recording_pass<pass_context>;
    constexpr std::array rigid_outputs{color, normal, depth_color, depth};
    constexpr std::array starfield_inputs{color, depth};
    constexpr std::array scene_color{color};
    constexpr std::array tone_color{ping_a};
    constexpr std::array edge_color{ping_b};
    constexpr std::array edge_inputs{ping_a, normal, depth_color};
    constexpr std::array host_color{host};
    const std::array passes{
        pass{recording_slot::frame_begin, {}, {}, &pass_context::upload_frame},
        pass{recording_slot::opaque, {}, rigid_outputs, &pass_context::rigid},
        pass{recording_slot::after_opaque, starfield_inputs, scene_color, &pass_context::starfield,
             resources.starfield != nullptr},
        pass{recording_slot::post_chain, scene_color, tone_color, &pass_context::tonemap},
        pass{recording_slot::post_chain, edge_inputs, edge_color, &pass_context::edge, outlined},
        pass{recording_slot::final_blit, outlined ? edge_color : tone_color, host_color, &pass_context::blit},
        pass{recording_slot::display_lines, host_color, host_color, &pass_context::lines, resources.lines != nullptr},
    };
    pass_context context{*this, renderer, frame, commands, target, resources, outlined};
    record_slots(std::span{passes}, context);
    return context.result;
}

} // namespace khaoz::render
