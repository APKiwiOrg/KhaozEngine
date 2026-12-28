#include "skin_pass.hpp"

#include "renderer_state.hpp"

namespace khaoz::render {

void count_skin_draw(khaoz_render_record_results& result, const skinned_mesh_view& mesh) noexcept {
    ++result.scene_draw_count;
    ++result.drawn_skinned_instance_count;
    result.skinned_triangle_count += mesh.index_count / 3U;
}

pass_access skin_pass::access(const pass_context& context) const {
    // The opaque pass runs in every frame and already requires the maps the programs of both arms sample.
    const auto attachments = opaque_attachments(context);
    const auto& skins = context.frame.images.skins;
    return {.reads = attachments,
            .writes = attachments,
            .active = skins.drawn_count != 0 && skins.deforms_on_cpu == deforms_on_cpu_};
}

void skin_pass::prepare(pass_context& context) {
    pipelines_ = {};
    for (const auto& skin : context.frame.images.skins.skins)
        if (auto& pipeline = pipelines_.at(skin.dissolving ? 1 : 0); skin.main_pass && pipeline == nullptr)
            pipeline = &create_pipeline(context, skin.dissolving);
    framebuffer_ = opaque_framebuffer(context);
}

void skin_pass::record(record_context& context) {
    const auto& commands = context.commands;
    auto& result = context.result;
    commands.set_framebuffer(framebuffer_);
    const frame_pipeline* bound = nullptr;
    for (uint32_t slot = 0; const auto& skin : context.frame.images.skins.skins) {
        const auto index = slot++;
        if (!skin.main_pass)
            continue;
        const auto mesh = context.renderer.assets.skinned_mesh_for_packet(skin.mesh_key);
        if (!mesh)
            continue;
        const auto* pipeline = pipelines_.at(skin.dissolving ? 1 : 0);
        if (pipeline != bound)
            commands.set_pipeline(pipeline->pipeline());
        bound = pipeline;
        draw(commands, index, skin, *mesh);
        ++result.recorded_draw_count;
        count_skin_draw(result, *mesh);
    }
    ++result.recorded_pass_count;
}

} // namespace khaoz::render
