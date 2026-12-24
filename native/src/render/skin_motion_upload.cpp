#include "skin_motion_upload.hpp"

#include "renderer_state.hpp"

#include <algorithm>

namespace khaoz::render {
namespace {

constexpr std::size_t world_bytes = sizeof(skin_pose::world);

static_assert(previous_skin_bytes >= world_bytes + KHAOZ_RENDER_MAX_SKIN_BONES * sizeof(khaoz_render_bone_matrix));

} // namespace

pass_access skin_motion_upload::access(const pass_context& context) const {
    const auto& images = context.frame.images;
    // A frame without motion gives the buffers up.
    return {.active = images.has_motion ? !images.skins.skins.empty() : palettes_.held() || positions_.held()};
}

void skin_motion_upload::pack_palettes(const pass_context& context) {
    const auto& skins = context.frame.images.skins;
    const auto& motion = *context.motion;
    palette_image_.resize(std::max(palette_image_.size(), skins.skins.size() * previous_skin_bytes));
    auto slot = palette_slots(skins.skins.size());
    for (std::size_t index = 0; index < skins.skins.size(); ++index) {
        const auto& skin = skins.skins[index];
        const auto& last = motion.skins[index];
        const auto& world = last ? last->world : skins.headers[index].header.model;
        const auto bones = last ? std::span{motion.bones}.subspan(last->first_bone, last->bone_count)
                                : std::span{skins.bones}.subspan(skin.first_bone, skin.bone_count);
        std::ranges::copy(std::as_bytes(std::span{world}), slot.begin());
        std::ranges::copy(std::as_bytes(bones), slot.subspan(world_bytes).begin());
        slot = slot.subspan(previous_skin_bytes);
    }
}

void skin_motion_upload::pack_positions(const pass_context& context) {
    const auto& skins = context.frame.images.skins;
    const auto& motion = *context.motion;
    position_image_.resize(skins.vertices.size());
    for (std::size_t index = 0; index < skins.skins.size(); ++index) {
        const auto& skin = skins.skins[index];
        const auto& last = motion.skins[index];
        const auto positions = std::span{position_image_}.subspan(skin.first_vertex, skin.vertex_count);
        const auto mesh = context.renderer.assets.skinned_mesh_for_packet(skin.mesh_key);
        // A mesh that left after prepare draws nothing.
        if (last && mesh)
            place_rest(*mesh->rest, std::span{motion.bones}.subspan(last->first_bone, last->bone_count),
                       {last->world, skins.fused_transforms}, positions);
        else
            place_deformed(std::span{skins.vertices}.subspan(skin.first_vertex, skin.vertex_count),
                           {skins.instances[index].model, skins.fused_transforms}, positions);
    }
}

void skin_motion_upload::prepare(pass_context& context) {
    const auto& images = context.frame.images;
    if (!images.has_motion) {
        palettes_.withdraw();
        positions_.withdraw();
        palette_image_.clear();
    } else if (images.skins.deforms_on_cpu) {
        pack_positions(context);
        positions_.reserve(context, position_image_.size());
    } else {
        pack_palettes(context);
        palettes_.reserve(context, images.skins.skins.size());
    }
}

void skin_motion_upload::record(pass_context& context) {
    const auto& images = context.frame.images;
    if (!images.has_motion)
        return;
    const auto send = [&](const staged_buffer& buffer, std::span<const std::byte> bytes,
                          khaoz_render_diagnostic_kind kind) {
        upload(context.commands, buffer.buffer(), bytes);
        context.diagnostics.keep_upload(kind, bytes);
        return bytes.size();
    };
    if (images.skins.deforms_on_cpu) {
        context.result.skinned_stream_upload_bytes += send(positions_, std::as_bytes(std::span{position_image_}),
                                                           KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_POSITIONS);
    } else {
        send(palettes_, palette_slots(images.skins.skins.size()), KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_PALETTES);
        // Managed uploads and counts the whole buffer.
        context.result.skinned_upload_bytes += static_cast<uint32_t>(palettes_.capacity()) * previous_skin_bytes;
    }
}

gfx::set_handle skin_motion_upload::posed_set(pass_context& context, gfx::layout_handle layout) const {
    return context.targets.resource_set(
        "skinned.motion", layout,
        std::array{frame_.motion()->frame.binding(),
                   gfx::resource_binding{palettes_.buffer().id(), 0, previous_skin_bytes}});
}

gfx::set_handle skin_motion_upload::deformed_set(pass_context& context, gfx::layout_handle layout) const {
    return context.targets.resource_set("deformed.motion", layout, std::array{frame_.motion()->frame.binding()});
}

void skin_motion_upload::publish() noexcept {
    palettes_.publish();
    positions_.publish();
}

void skin_motion_upload::discard() noexcept {
    palettes_.discard();
    positions_.discard();
}

void skin_motion_upload::abandon() noexcept {
    palettes_.abandon();
    positions_.abandon();
}

} // namespace khaoz::render
