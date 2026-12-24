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
    return {.active = images.has_motion ? !images.skins.skins.empty() : palettes_.held()};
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

void skin_motion_upload::prepare(pass_context& context) {
    const auto& images = context.frame.images;
    if (!images.has_motion) {
        palettes_.withdraw();
        palette_image_.clear();
    } else if (!images.skins.deforms_on_cpu) {
        pack_palettes(context);
        palettes_.reserve(context, images.skins.skins.size());
    }
}

void skin_motion_upload::record(pass_context& context) {
    const auto& images = context.frame.images;
    if (!images.has_motion || images.skins.deforms_on_cpu)
        return;
    const auto image = palette_slots(images.skins.skins.size());
    upload(context.commands, palettes_.buffer(), image);
    context.diagnostics.publish(KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_PALETTES, image);
    // Managed uploads and counts the whole buffer.
    context.result.skinned_upload_bytes += static_cast<uint32_t>(palettes_.capacity()) * previous_skin_bytes;
}

gfx::set_handle skin_motion_upload::posed_set(pass_context& context, gfx::layout_handle layout) const {
    return context.targets.resource_set(
        "skinned.motion", layout,
        std::array{frame_.motion()->frame.binding(),
                   gfx::resource_binding{palettes_.buffer().id(), 0, previous_skin_bytes}});
}

void skin_motion_upload::publish() noexcept {
    palettes_.publish();
}

void skin_motion_upload::discard() noexcept {
    palettes_.discard();
}

void skin_motion_upload::abandon() noexcept {
    palettes_.abandon();
}

} // namespace khaoz::render
