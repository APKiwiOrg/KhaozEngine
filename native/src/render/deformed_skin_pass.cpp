#include "deformed_skin_pass.hpp"

#include "renderer_state.hpp"
#include "skin_motion_upload.hpp"

namespace khaoz::render {

pass_access deformed_skin_upload::access(const pass_context& context) const {
    return {.active = !context.frame.images.skins.instances.empty()};
}

void deformed_skin_upload::prepare(pass_context& context) {
    const auto& skins = context.frame.images.skins;
    vertices_.reserve(context, skins.vertices.size());
    instances_.reserve(context, skins.instances.size());
}

void deformed_skin_upload::record(record_context& context) {
    const auto& skins = context.frame.images.skins;
    upload(context.commands, vertices_.buffer(), skins.vertices);
    upload(context.commands, instances_.buffer(), skins.instances);
    context.result.skinned_stream_upload_bytes =
        std::as_bytes(std::span{skins.vertices}).size() + std::as_bytes(std::span{skins.instances}).size();
}

void deformed_skin_upload::draw(const gfx::recorder& commands, uint32_t index, const packed_skin& skin,
                                const skinned_mesh_view& mesh) const {
    commands.set_vertex_buffer(0, vertices_.buffer());
    commands.set_vertex_buffer(1, instances_.buffer());
    commands.set_index_buffer(mesh.indices, mesh.index_format);
    commands.draw_indexed(mesh.index_count, 1, 0, static_cast<int32_t>(skin.first_vertex), index);
}

void deformed_skin_upload::publish() noexcept {
    vertices_.publish();
    instances_.publish();
}

void deformed_skin_upload::discard() noexcept {
    vertices_.discard();
    instances_.discard();
}

void deformed_skin_upload::abandon() noexcept {
    vertices_.abandon();
    instances_.abandon();
}

const frame_pipeline& deformed_pipeline(pass_context& context, bool dissolving) {
    if (!context.targets.layout().key().output.motion)
        return rigid_pipeline(context, dissolving ? "model.rigid-dissolve" : "model.rigid");
    return rigid_pipeline(context, dissolving ? "model.cpu-skinned-dissolve-motion" : "model.cpu-skinned-motion",
                          {{sizeof(frame_vec3)}, gfx::vertex_format::float3});
}

const frame_pipeline& deformed_skin_pass::create_pipeline(pass_context& context, bool dissolving) const {
    return deformed_pipeline(context, dissolving);
}

void deformed_skin_pass::bind_shared_rows(pass_context& context) {
    motion_set_ =
        context.frame.images.has_motion ? motion_.deformed_set(context, any_pipeline().layout(1)) : gfx::set_handle{};
}

void deformed_skin_pass::draw(const gfx::recorder& commands, uint32_t index, const packed_skin& skin,
                              const skinned_mesh_view& mesh) const {
    commands.set_resource_set(0, mesh.rigid_set);
    if (motion_set_.id() != 0) {
        commands.set_resource_set(1, motion_set_);
        commands.set_vertex_buffer(2, motion_.positions());
    }
    uploads_.draw(commands, index, skin, mesh);
}

} // namespace khaoz::render
