#include "ground_surface.hpp"

namespace khaoz::worlddata::map {
namespace {

using enum refusal_reason;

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

std::optional<refusal> check_cell(const ground_surface& surface, const surface_patch_view& patch,
                                  std::size_t index) noexcept {
    const auto& [min_x, min_z, width, depth] = patch.rectangle;
    const auto x = static_cast<std::int32_t>(index % static_cast<std::size_t>(width));
    const auto z = static_cast<std::int32_t>(index / static_cast<std::size_t>(width));
    const auto& cell = patch.cells[index];
    if (surface.policy == 0 && (cell.flags & cell_no_draw) != 0)
        return refusal(surface_native_no_draw_unsupported)
            .surface_id(surface.id)
            .patch(patch.key)
            .slot_cell(slot_cell(min_x + x, min_z + z))
            .field_path(indexed_path("Cells", static_cast<std::int32_t>(index), ".Flags"));
    const auto split = split_sw_ne(heights_of(patch, x, z), {cell.cut, cell.rotation, cell.topology});
    if (const auto* error = std::get_if<refusal>(&split))
        return *error;
    return std::nullopt;
}

std::size_t cell_total(const surface_patch_view& patch) noexcept {
    return static_cast<std::size_t>(patch.rectangle.width) * static_cast<std::size_t>(patch.rectangle.depth);
}

} // namespace

std::variant<validated_ground, refusal> validate_ground(const ground_surface& surface,
                                                        const surface_patch& patch) noexcept {
    const auto& data = patch.data();
    if (const auto error = check_surface(surface, data.key))
        return *error;
    for (std::size_t index = 0; index < cell_total(data); ++index)
        if (const auto error = check_cell(surface, data, index))
            return *error;
    return validated_ground{surface, data};
}

std::optional<std::size_t> leading_valid_cells(const ground_surface& surface, const surface_patch& patch) noexcept {
    const auto& data = patch.data();
    auto fault = check_surface(surface, data.key);
    std::size_t index = 0;
    while (!fault && index < cell_total(data)) {
        fault = check_cell(surface, data, index);
        index += fault ? 0U : 1U;
    }
    if (fault && fault->reason == refusal_reason::out_of_memory)
        return std::nullopt;
    return index;
}

} // namespace khaoz::worlddata::map
