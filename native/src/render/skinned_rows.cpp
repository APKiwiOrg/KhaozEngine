#include "skinned_rows.hpp"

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

std::optional<skinned_row_failure> check_skinned_rows(std::span<const std::byte> rows, std::span<const std::byte> bones,
                                                      skinned_mesh_lookup meshes) noexcept {
    const auto palette = bones.size() / sizeof(khaoz_render_bone_matrix);
    const auto count = static_cast<uint32_t>(skinned_row_count(rows));
    for (uint32_t index = 0; index < count; ++index) {
        const auto row = skinned_row(rows, index);
        if (row.bone_count > KHAOZ_RENDER_MAX_SKIN_BONES)
            return skinned_row_failure{KHAOZ_RENDER_REASON_SKIN_BONE_COUNT, index, KHAOZ_RENDER_MAX_SKIN_BONES,
                                       row.bone_count};
        const auto mesh_bones = meshes(row.mesh_key);
        if (mesh_bones && *mesh_bones != row.bone_count)
            return skinned_row_failure{KHAOZ_RENDER_REASON_SKIN_BONE_COUNT, index, *mesh_bones, row.bone_count};
        const auto end = uint64_t{row.first_bone} + row.bone_count;
        if (end > palette)
            return skinned_row_failure{KHAOZ_RENDER_REASON_SKIN_BONE_RANGE, index, palette, end};
    }
    return std::nullopt;
}

} // namespace khaoz::render
