#include "ground_surface.hpp"

#include <array>
#include <charconv>

namespace khaoz::worlddata::map {
namespace {

using enum refusal_reason;
constexpr std::uint8_t invalid_resolution = 2;

refusal_text cell_flags_path(std::size_t index) noexcept {
    constexpr std::string_view head = "Cells[", tail = "].Flags";
    std::array<char, 32> text{};
    auto* cursor = std::copy(head.begin(), head.end(), text.data());
    cursor = std::to_chars(cursor, text.data() + text.size(), index).ptr;
    cursor = std::copy(tail.begin(), tail.end(), cursor);
    return std::string_view(text.data(), static_cast<std::size_t>(cursor - text.data()));
}

std::optional<refusal> check_surface(const ground_surface& surface, patch_key_view key) noexcept {
    constexpr auto paint = static_cast<std::uint8_t>(surface_role::paint_override);
    if (surface.role != paint && surface.paint_priority != 0)
        return refusal(surface_paint_priority_misplaced)
            .surface_id(surface.id)
            .field_path("PaintPriority")
            .actual_integer(surface.paint_priority);
    const bool other_id = surface.id != key.surface_id;
    const bool bad_role = surface.role > paint;
    const bool bad_policy = surface.policy > static_cast<std::uint8_t>(presence_policy::legacy_tile_world);
    if (other_id || bad_role || bad_policy) {
        auto error = refusal(other_id ? authored_value_mismatch : schema_enum_unsupported)
                         .surface_id(surface.id)
                         .patch(key)
                         .resolution_status(invalid_resolution)
                         .field_path(other_id   ? "Key.SurfaceId"
                                     : bad_role ? "Role"
                                                : "PresencePolicy");
        if (!other_id)
            error.enum_type(bad_role ? "MapSurfaceRole" : "MapPresencePolicy")
                .actual_integer(bad_role ? surface.role : surface.policy);
        return error;
    }
    if (surface.policy != 0 && !is_imported_frame(surface.frame))
        return refusal(surface_legacy_recipe_required).surface_id(surface.id).patch(key).field_path("Frame");
    return std::nullopt;
}

std::optional<refusal> check_cells(const ground_surface& surface, const surface_patch_view& patch) noexcept {
    const auto& [min_x, min_z, width, depth] = patch.rectangle;
    for (std::int32_t z = 0; z < depth; ++z) {
        for (std::int32_t x = 0; x < width; ++x) {
            const auto index = static_cast<std::size_t>(std::int64_t{z} * width + x);
            const auto& cell = patch.cells[index];
            if (surface.policy == 0 && (cell.flags & cell_no_draw) != 0)
                return refusal(surface_native_no_draw_unsupported)
                    .surface_id(surface.id)
                    .patch(patch.key)
                    .slot_cell(slot_cell(min_x + x, min_z + z))
                    .field_path(cell_flags_path(index));
            const auto split = split_sw_ne(heights_of(patch, x, z), {cell.cut, cell.rotation, cell.topology});
            if (const auto* error = std::get_if<refusal>(&split))
                return *error;
        }
    }
    return std::nullopt;
}

} // namespace

std::variant<validated_ground, refusal> validate_ground(const ground_surface& surface,
                                                        const surface_patch& patch) noexcept {
    const auto& data = patch.data();
    if (const auto error = check_surface(surface, data.key))
        return *error;
    if (const auto error = check_cells(surface, data))
        return *error;
    return validated_ground{surface, data};
}

} // namespace khaoz::worlddata::map
