#include "skinned_rows.hpp"

#include "skin_room.hpp"

#include <cstring>

namespace khaoz::render {

std::size_t skinned_row_count(std::span<const std::byte> rows) noexcept {
    return rows.size() / sizeof(khaoz_render_skinned_instance);
}

khaoz_render_skinned_instance skinned_row(std::span<const std::byte> rows, std::size_t index) noexcept {
    khaoz_render_skinned_instance row{};
    std::memcpy(&row, rows.subspan(index * sizeof(row), sizeof(row)).data(), sizeof(row));
    return row;
}

std::optional<skinned_row_failure> check_skinned_rows(std::span<const std::byte> rows, std::size_t palette_bones,
                                                      skinned_mesh_lookup meshes, bool on_cpu) noexcept {
    skin_room room{on_cpu};
    const auto count = static_cast<uint32_t>(skinned_row_count(rows));
    for (uint32_t index = 0; index < count; ++index) {
        const auto row = skinned_row(rows, index);
        if (row.bone_count > KHAOZ_RENDER_MAX_SKIN_BONES)
            return skinned_row_failure{KHAOZ_RENDER_REASON_SKIN_BONE_COUNT, index, KHAOZ_RENDER_MAX_SKIN_BONES,
                                       row.bone_count};
        const auto mesh = meshes(row.mesh_key);
        if (mesh && mesh->bone_count != row.bone_count)
            return skinned_row_failure{KHAOZ_RENDER_REASON_SKIN_BONE_COUNT, index, mesh->bone_count, row.bone_count};
        const auto end = uint64_t{row.first_bone} + row.bone_count;
        if (end > palette_bones)
            return skinned_row_failure{KHAOZ_RENDER_REASON_SKIN_BONE_RANGE, index, palette_bones, end};
        const auto wanted = mesh ? room.wanted(*mesh, row.bone_count) : 0;
        if (!room.take(wanted))
            return skinned_row_failure{KHAOZ_RENDER_REASON_BLOCK_COUNT, index, room.left(), wanted};
    }
    return std::nullopt;
}

} // namespace khaoz::render
