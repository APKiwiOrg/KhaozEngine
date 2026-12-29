#include "space_lower_cell.hpp"

#include "space_geometry.hpp"

#include <array>
#include <limits>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using enum refusal_reason;
using enum lower_cell_kind;
constexpr auto short_min = std::numeric_limits<std::int16_t>::min();
constexpr auto short_max = std::numeric_limits<std::int16_t>::max();

space_refusal cell_failure(refusal_reason reason, std::string_view id, const space_footprint& footprint,
                           patch_key_view key, std::int32_t slot) noexcept {
    space_refusal error{reason};
    error.detail.record_id(id).patch(key).slot_cell(slot);
    if (footprint.lower.surface_id)
        error.detail.surface_id(*footprint.lower.surface_id);
    error.space_id = footprint.space.id;
    return error;
}

} // namespace

std::optional<space_refusal> check_legacy_exterior(std::string_view id, const space_footprint& footprint,
                                                   std::string_view space, const space_record& record,
                                                   const effective_surface* surface) noexcept {
    if (footprint.lower.kind != bound_kind::legacy_exterior_v1 &&
        footprint.upper.kind != bound_kind::legacy_exterior_v1)
        return std::nullopt;

    const auto finding = [&](refusal_reason reason, std::string_view field) {
        space_refusal error{reason};
        error.detail.record_id(id).patch(footprint.lattice).field_path(field);
        if (surface != nullptr)
            error.detail.surface_id(surface->ground.id);
        else if (footprint.lower.surface_id)
            error.detail.surface_id(*footprint.lower.surface_id);
        error.space_id = space;
        return error;
    };
    if (record.kind != space_kind::exterior)
        return finding(legacy_exterior_space_required, "Space.Kind");
    if (footprint.upper.kind != bound_kind::open_top)
        return finding(legacy_exterior_open_top_required, "Upper.Kind");
    if (surface == nullptr)
        return finding(schema_value_required, "Lower.Surface");
    if (surface->ground.role != static_cast<std::uint8_t>(surface_role::support_floor))
        return finding(surface_legacy_recipe_required, "Lower.Surface.Role");
    if (surface->ground.policy != static_cast<std::uint8_t>(presence_policy::legacy_tile_world))
        return finding(surface_legacy_recipe_required, "Lower.Surface.PresencePolicy");
    if (!is_imported_frame(surface->ground.frame))
        return finding(surface_legacy_recipe_required, "Lower.Surface.Frame");
    if (footprint.lattice.surface_id != surface->ground.id)
        return finding(authored_ownership_mismatch, "Lattice.SurfaceId");
    return std::nullopt;
}

lower_cell_classification classify_lower_cell(const map_effective_view& view, std::string_view id,
                                              const space_footprint& footprint, lattice_cell cell) noexcept {
    const auto patch = patch_for_cell(footprint.lower.surface_id.value_or(footprint.lattice.surface_id), cell);
    const auto slot = slot_cell(cell.x, cell.z);
    const auto found = view.record(footprint.space);
    const auto* space = found.record != nullptr ? std::get_if<space_record>(&found.record->value) : nullptr;
    if (space == nullptr) {
        auto error = cell_failure(found.record == nullptr ? patch_unavailable : reference_kind_mismatch, id, footprint,
                                  footprint.space.anchor, slot);
        error.patch_status = found.status;
        error.related_record_id = footprint.space.id;
        error.expected_record_type = "MapSpaceDoc";
        if (found.record != nullptr)
            error.detail.record_type(record_type_name(found.record->value));
        return {unavailable, patch, slot, {}, error};
    }
    const auto* surface = footprint.lower.surface_id ? view.surface(*footprint.lower.surface_id) : nullptr;
    if (auto recipe = check_legacy_exterior(id, footprint, found.record->id, *space, surface))
        return {invalid_recipe, patch, slot, {}, recipe};
    if (surface == nullptr)
        return {unavailable, patch, slot, {}, cell_failure(reference_missing, id, footprint, patch, slot)};

    const auto read = view.patch(patch);
    if (read.status == surface_patch_status::known_empty)
        return {known_hole, patch, slot, {}, {}};
    if (read.status != surface_patch_status::present || read.payload == nullptr) {
        auto error = cell_failure(patch_unavailable, id, footprint, patch, slot);
        error.patch_status = read.status;
        return {unavailable, patch, slot, {}, error};
    }
    return classify_lower_patch(id, footprint, surface->ground, read.payload->data(), slot);
}

lower_cell_classification classify_lower_patch(std::string_view id, const space_footprint& footprint,
                                               const ground_surface& surface, const surface_patch_view& patch,
                                               std::int32_t slot) noexcept {
    const auto& r = patch.rectangle;
    const auto x = slot % 64 - r.min_x, z = slot / 64 - r.min_z;
    if (x < 0 || x >= r.width || z < 0 || z >= r.depth)
        return {known_hole, patch.key, slot, {}, {}};
    const auto index = static_cast<std::size_t>(z) * static_cast<std::size_t>(r.width) + static_cast<std::size_t>(x);
    if ((patch.presence[index / 64] & (std::uint64_t{1} << (index % 64))) == 0)
        return {known_hole, patch.key, slot, {}, {}};
    const auto& cell = patch.cells[index];
    const bool fallback = surface.policy == static_cast<std::uint8_t>(presence_policy::legacy_tile_world) &&
                          (cell.underlay == 0 || (cell.flags & cell_no_draw) != 0);
    if (!fallback)
        return {physical, patch.key, slot, {}, {}};
    if (footprint.lower.kind == bound_kind::support_floor)
        return {untagged_legacy, patch.key, slot, {}, {}};

    const auto heights = heights_of(patch, x, z);
    const std::array<std::pair<std::string_view, std::int32_t>, 4> corners{{
        {"h00", heights.sw},
        {"h10", heights.se},
        {"h01", heights.nw},
        {"h11", heights.ne},
    }};
    for (const auto& [field, height] : corners) {
        if (height < short_min || height > short_max) {
            auto error = cell_failure(value_outside_range, id, footprint, patch.key, slot);
            error.detail.field_path(field).actual_integer(height).minimum_integer(short_min).maximum_integer(short_max);
            return {invalid_recipe, patch.key, slot, {}, error};
        }
    }
    return {legacy_non_capture, patch.key, slot, space_legacy_tag{patch.key, slot}, {}};
}

} // namespace khaoz::worlddata::map
