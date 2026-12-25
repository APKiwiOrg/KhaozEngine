#include "outline_images.hpp"

#include "frame_packet.hpp"
#include "outline_rows.hpp"
#include "packet_rows.hpp"

#include <algorithm>

namespace khaoz::render {
namespace {

using group_row = khaoz_render_outline_group;
using part_row = khaoz_render_outline_part;

outline_slot pack_slot(const part_row& part, float alpha_cutoff, const interior_cut_image& interior,
                       std::span<const float, 16> projection, std::span<const float, 3> origin) noexcept {
    outline_slot slot{};
    std::ranges::copy(projection, slot.view_projection.begin());
    std::ranges::copy(part.transform, slot.world.begin());
    const std::array anchor{part.anchor_x, part.anchor_y, part.anchor_z};
    const bool anchored = (part.flags & KHAOZ_RENDER_RIGID_ANCHORED) != 0;
    for (std::size_t axis = 0; axis < anchor.size(); ++axis) {
        auto& lane = slot.world[12 + axis];
        lane = anchored ? anchor_relative(anchor[axis], origin[axis], lane) : lane - origin[axis];
        slot.render_origin[axis] = origin[axis];
    }
    slot.params = {alpha_cutoff, part.dissolve, part.dissolve_complement, 0.0F};
    if (part.kind == KHAOZ_RENDER_OUTLINE_RIGID && (part.flags & KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS) != 0) {
        slot.params[3] = 1.0F;
        slot.interior_window = interior.window;
        slot.interior_heights = interior.heights;
    }
    return slot;
}

outline_composite pack_composite(const frame_packet& packet, const group_row& group, bool mipped) noexcept {
    const auto& view = packet.view;
    const auto width = static_cast<float>(view.display_width);
    const auto height = static_cast<float>(view.display_height);
    const auto upscale =
        managed_max(width / static_cast<float>(view.internal_width), height / static_cast<float>(view.internal_height));
    const bool pixelated = packet.quality.pixelated != 0;
    return {{group.color[0], group.color[1], group.color[2], group.color[3]},
            {1.0F / width, 1.0F / height, group.width, packet.post.clear_color[0]},
            {pixelated ? 1.0F : 0.0F, pixelated ? 0.0F : managed_max(0.0F, upscale - 1.0F),
             mipped ? managed_max(0.0F, group.internal_to_display_log2) : 0.0F,
             group.occlusion == KHAOZ_RENDER_OUTLINE_NOT_OCCLUDED ? 1.0F : 0.0F}};
}

} // namespace

void outline_images::pack(const frame_packet& packet, const interior_cut_image& interior,
                          std::span<const float, 16> projection, bool mipped) {
    slots.clear();
    parts.clear();
    poses.begin();
    groups.clear();
    composites.clear();
    queued = !packet.outline_parts.empty();
    supported = queued;
    const auto group_count = packet_row_count<group_row>(packet.outline_groups);
    for (std::size_t index = 0; index < group_count; ++index) {
        const auto group = packet_row<group_row>(packet.outline_groups, index);
        supported &= group.occlusion <= KHAOZ_RENDER_OUTLINE_NOT_OCCLUDED;
        const auto first = static_cast<uint32_t>(slots.size());
        for (uint32_t row = 0; row < group.part_count; ++row) {
            const auto part = packet_row<part_row>(packet.outline_parts, std::size_t{group.first_part} + row);
            if (fully_dissolved(part))
                continue;
            if (const auto alpha_cutoff = add_part(packet, part))
                slots.push_back(pack_slot(part, *alpha_cutoff, interior, projection, packet.view.render_origin));
        }
        const auto count = static_cast<uint32_t>(slots.size()) - first;
        if (count == 0)
            continue;
        groups.push_back({first, count, group.occlusion == KHAOZ_RENDER_OUTLINE_SCENE_DEPTH});
        composites.push_back(pack_composite(packet, group, mipped));
    }
    poses.finish();
}

void outline_images::drop_interior_cut() noexcept {
    for (auto& slot : slots)
        slot.interior_window = slot.interior_heights = {};
}

std::optional<float> outline_images::add_part(const frame_packet& packet, const part_row& part) {
    const auto& meshes = packet.outline_meshes;
    if (part.kind == KHAOZ_RENDER_OUTLINE_SKINNED) {
        const auto skin = meshes.skins(part.mesh_key);
        if (!skin)
            return std::nullopt;
        parts.push_back(poses.add(packet, part, *skin));
        return skin->alpha_cutoff;
    }
    if (part.kind != KHAOZ_RENDER_OUTLINE_RIGID) {
        supported = false;
        return std::nullopt;
    }
    const auto alpha_cutoff = meshes.rigid_cutoff(part.mesh_key);
    if (alpha_cutoff)
        parts.push_back({.mesh_key = part.mesh_key});
    return alpha_cutoff;
}

bool outline_images::image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept {
    switch (kind) {
    case KHAOZ_RENDER_IMAGE_OUTLINE_PARTS:
        bytes = std::as_bytes(std::span{slots});
        return true;
    case KHAOZ_RENDER_IMAGE_OUTLINE_COMPOSITES:
        bytes = std::as_bytes(std::span{composites});
        return true;
    case KHAOZ_RENDER_IMAGE_OUTLINE_PALETTES:
        bytes = std::as_bytes(std::span{poses.palettes});
        return true;
    case KHAOZ_RENDER_IMAGE_OUTLINE_VERTICES:
        bytes = std::as_bytes(std::span{poses.vertices});
        return true;
    default:
        return false;
    }
}

} // namespace khaoz::render
