#include "skinned_rows.hpp"

#include "shadow_cast_kind.hpp"
#include "skin_room.hpp"

#include <cstring>

namespace khaoz::render {

namespace {

// Whether the view or a shadow map can keep the skin of a row. The packer decides with the maps at hand.
bool can_be_kept(const khaoz_render_skinned_instance& row) noexcept {
    const bool in_view =
        (row.flags & KHAOZ_RENDER_RIGID_SHADOW_ONLY) == 0 && (row.flags & KHAOZ_RENDER_RIGID_MAIN_PASS_CULLED) == 0;
    return in_view || cast_kind(row) != shadow_cast_kind::none;
}

} // namespace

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
    // A slot of the last poses is the larger one of the two a skin can take.
    skin_room<previous_skin_bytes> room{on_cpu};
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
        if (!mesh || !can_be_kept(row))
            continue;
        const auto wanted = room.wanted(*mesh);
        if (!room.take(wanted))
            return skinned_row_failure{KHAOZ_RENDER_REASON_BLOCK_COUNT, index, room.left(), wanted};
    }
    return std::nullopt;
}

} // namespace khaoz::render
