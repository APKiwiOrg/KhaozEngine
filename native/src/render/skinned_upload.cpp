#include "skinned_upload.hpp"

#include "buffer_limits.hpp"
#include "renderer_state.hpp"

#include <algorithm>

namespace khaoz::render {

void draw_rest(const gfx::recorder& commands, const skinned_mesh_view& mesh) {
    commands.set_vertex_buffer(0, mesh.vertices);
    commands.set_index_buffer(mesh.indices, mesh.index_format);
    commands.draw_indexed(mesh.index_count);
}

pass_access skinned_upload::access(const pass_context& context) const {
    return {.active = !context.frame.images.skins.headers.empty()};
}

void skinned_upload::prepare(pass_context& context) {
    const auto& skins = context.frame.images.skins;
    headers_.reserve(context, skins.headers.size());
    palettes_.reserve(context, skins.skins.size());
    // The rest of a slot keeps what an earlier frame left, so callers keep bone indices below the bone count.
    palette_image_.resize(skins.skins.size() * skin_palette_bytes);
    auto slot = std::span{palette_image_};
    for (const auto& skin : skins.skins) {
        const auto bones = std::as_bytes(std::span{skins.bones}.subspan(skin.first_bone, skin.bone_count));
        std::ranges::copy(bones, slot.begin());
        slot = slot.subspan(skin_palette_bytes);
    }
}

void skinned_upload::record(record_context& context) {
    const auto& skins = context.frame.images.skins;
    upload(context.commands, headers_.buffer(), skins.headers);
    upload(context.commands, palettes_.buffer(), palette_image_);
    // Managed counts what a slot carries, and writes no header for a skin only a shadow map sees.
    add_bytes(context.result.skinned_upload_bytes, skins.bones.size() * sizeof(khaoz_render_bone_matrix) +
                                                       uint64_t{skins.drawn_count} * sizeof(skin_header));
}

gfx::set_handle skinned_upload::palette_set(pass_context& context, gfx::layout_handle layout) const {
    return context.targets.resource_set(
        "skinned.palette", layout, std::array{gfx::resource_binding{palettes_.buffer().id(), 0, skin_palette_bytes}});
}

void skinned_upload::publish() noexcept {
    headers_.publish();
    palettes_.publish();
}

void skinned_upload::discard() noexcept {
    headers_.discard();
    palettes_.discard();
}

void skinned_upload::abandon() noexcept {
    headers_.abandon();
    palettes_.abandon();
}

} // namespace khaoz::render
