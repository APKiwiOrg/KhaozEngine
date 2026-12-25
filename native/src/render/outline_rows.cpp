#include "outline_rows.hpp"

#include "outline_images.hpp"
#include "packet_rows.hpp"
#include "skin_room.hpp"

namespace khaoz::render {

bool fully_dissolved(const khaoz_render_outline_part& part) noexcept {
    return part.dissolve_complement != 0.0F ? part.dissolve <= 0.0F : part.dissolve >= 1.0F;
}

std::optional<outline_pose_failure> check_outline_poses(std::span<const std::byte> parts, std::size_t bones,
                                                        skinned_mesh_lookup meshes) noexcept {
    const auto count = static_cast<uint32_t>(packet_row_count<khaoz_render_outline_part>(parts));
    for (uint32_t index = 0; index < count; ++index) {
        const auto part = packet_row<khaoz_render_outline_part>(parts, index);
        if (part.kind != KHAOZ_RENDER_OUTLINE_SKINNED || fully_dissolved(part))
            continue;
        const auto mesh = meshes(part.mesh_key);
        if (!mesh)
            continue;
        if (part.bone_count > KHAOZ_RENDER_MAX_SKIN_BONES)
            return outline_pose_failure{KHAOZ_RENDER_BLOCK_OUTLINE_PARTS, index, KHAOZ_RENDER_MAX_SKIN_BONES,
                                        part.bone_count};
        if (part.bone_count != mesh->bone_count)
            return outline_pose_failure{KHAOZ_RENDER_BLOCK_OUTLINE_PARTS, index, mesh->bone_count, part.bone_count};
        const auto end = uint64_t{part.first_bone} + part.bone_count;
        if (end > bones)
            return outline_pose_failure{KHAOZ_RENDER_BLOCK_OUTLINE_BONES, index, bones, end};
    }
    return std::nullopt;
}

std::optional<outline_room_failure> check_outline_room(const outline_rows& rows, skinned_mesh_lookup meshes,
                                                       bool on_cpu) noexcept {
    uint64_t slots = 0;
    skin_room room{on_cpu};
    const auto count = static_cast<uint32_t>(packet_row_count<khaoz_render_outline_group>(rows.groups));
    for (uint32_t index = 0; index < count; ++index) {
        const auto group = packet_row<khaoz_render_outline_group>(rows.groups, index);
        const auto left = items_left(sizeof(outline_slot), slots);
        if (group.part_count > left)
            return outline_room_failure{index, left, group.part_count};
        slots += group.part_count;
        for (uint32_t row = 0; row < group.part_count; ++row) {
            const auto part = packet_row<khaoz_render_outline_part>(rows.parts, std::size_t{group.first_part} + row);
            if (part.kind != KHAOZ_RENDER_OUTLINE_SKINNED || fully_dissolved(part))
                continue;
            const auto mesh = meshes(part.mesh_key);
            const auto wanted = mesh ? room.wanted(*mesh, KHAOZ_RENDER_MAX_SKIN_BONES) : 0;
            if (!room.take(wanted))
                return outline_room_failure{index, room.left(), wanted};
        }
    }
    return std::nullopt;
}

} // namespace khaoz::render
