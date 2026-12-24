#include "outline_images.hpp"

#include "frame_packet.hpp"
#include "packet_rows.hpp"

#include <algorithm>

namespace khaoz::render {
namespace {

using group_row = khaoz_render_outline_group;
using part_row = khaoz_render_outline_part;

bool fully_dissolved(const part_row& part) noexcept {
    return part.dissolve_complement != 0.0F ? part.dissolve <= 0.0F : part.dissolve >= 1.0F;
}

outline_slot pack_slot(const part_row& part, float alpha_cutoff, std::span<const float, 16> projection,
                       std::span<const float, 3> origin) noexcept {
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

void outline_images::pack(const frame_packet& packet, std::span<const float, 16> projection, bool mipped) {
    slots.clear();
    meshes.clear();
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
            if (part.kind != KHAOZ_RENDER_OUTLINE_RIGID) {
                supported &=
                    part.kind == KHAOZ_RENDER_OUTLINE_SKINNED && !packet.outline_meshes.skin_lives(part.mesh_key);
                continue;
            }
            const auto alpha_cutoff = packet.outline_meshes.rigid_cutoff(part.mesh_key);
            if (!alpha_cutoff)
                continue;
            slots.push_back(pack_slot(part, *alpha_cutoff, projection, packet.view.render_origin));
            meshes.push_back(part.mesh_key);
        }
        const auto count = static_cast<uint32_t>(slots.size()) - first;
        if (count == 0)
            continue;
        groups.push_back({first, count, group.occlusion == KHAOZ_RENDER_OUTLINE_SCENE_DEPTH});
        composites.push_back(pack_composite(packet, group, mipped));
    }
}

bool outline_images::image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept {
    switch (kind) {
    case KHAOZ_RENDER_IMAGE_OUTLINE_PARTS:
        bytes = std::as_bytes(std::span{slots});
        return true;
    case KHAOZ_RENDER_IMAGE_OUTLINE_COMPOSITES:
        bytes = std::as_bytes(std::span{composites});
        return true;
    default:
        return false;
    }
}

} // namespace khaoz::render
