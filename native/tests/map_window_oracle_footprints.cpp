#include "map_window_oracle_footprints.hpp"

#include "worlddata/map/space_geometry.hpp"
#include "worlddata/map/surface_scope.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <optional>
#include <ostream>
#include <string_view>
#include <variant>
#include <vector>

namespace map_window_oracle {
namespace {

struct bound_patch {
    patch_key_view key;
    membership_rect box;
    bool populated;
};

std::optional<membership_rect> posed_box(const khaoz::fp::FpScope& fp, const effective_surface& surface,
                                         lattice_rect rectangle) {
    const auto pose = pose_for(surface.pose);
    std::array<exact_xz, 4> points;
    std::size_t index = 0;
    for (const auto x : {rectangle.min_x, rectangle.max_x})
        for (const auto z : {rectangle.min_z, rectangle.max_z}) {
            const auto vertex = surface_vertex(fp, surface.ground.frame, pose_ptr(pose), {x, z, 1});
            const auto* at = std::get_if<exact_xz>(&vertex);
            if (!at)
                return std::nullopt;
            points[index++] = *at;
        }
    return polygon_extent(points);
}

auto bound_patches(const khaoz::fp::FpScope& fp, const effective_surface& surface, const effective_source_input* whole,
                   const membership_rect& lattice) {
    std::vector<bound_patch> result;
    if (!whole)
        return result;
    for (const auto& row : whole->patches) {
        const auto patch = row.patch->data();
        if (patch.key.surface_id != surface.ground.id)
            continue;
        const auto rectangle = patch.rectangle;
        const auto x = patch.key.slot_x * slot_cells_per_side + rectangle.min_x;
        const auto z = patch.key.slot_z * slot_cells_per_side + rectangle.min_z;
        const auto placed = posed_box(fp, surface, {x, z, x + rectangle.width, z + rectangle.depth});
        if (placed && lattice.touches(*placed))
            result.push_back(
                {patch.key, *placed, std::ranges::any_of(patch.presence, [](auto mask) { return mask != 0; })});
    }
    return result;
}

bool positive_overlap(const membership_rect& left, const membership_rect& right) {
    return left.minimum.x < right.maximum.x && right.minimum.x < left.maximum.x && left.minimum.z < right.maximum.z &&
           right.minimum.z < left.maximum.z;
}

bool readable_bound(const map_effective_view& view, const bound_patch& patch) {
    const auto answer = view.patch(patch.key);
    return (answer.status == surface_patch_status::present && answer.payload) ||
           (!patch.populated && answer.status == surface_patch_status::known_empty);
}

void require_bound(std::ostream& errors, const map_effective_view& view, const effective_source_input* whole,
                   const map_effective_view* all, const khaoz::fp::FpScope& fp, std::string_view id,
                   std::string_view wanted, std::span<const membership_rect> visible_cells,
                   const membership_rect& lattice) {
    const auto label = all ? " roles " : " closed ";
    const auto* bound = view.surface(wanted);
    if (!bound) {
        if (!all || all->surface(wanted))
            errors << label << id << " lacks bound surface " << wanted << ';';
        return;
    }
    for (const auto& patch : bound_patches(fp, *bound, whole, lattice))
        if (std::ranges::any_of(visible_cells, [&](const auto& cell) { return positive_overlap(cell, patch.box); }) &&
            !readable_bound(view, patch) && (!all || readable_bound(*all, patch)))
            errors << label << id << " lacks bound patch " << patch.key.surface_id << '/' << patch.key.slot_x << '/'
                   << patch.key.slot_z << ';';
}

} // namespace

void check_footprint_bounds(std::ostream& errors, const map_effective_view& view, const effective_source_input* whole,
                            std::string_view id, const space_footprint& footprint, const map_effective_view* all) {
    const auto* lattice = view.surface(footprint.lattice.surface_id);
    if (!lattice)
        return;
    membership_rect scope{};
    if (scope_rectangle(view.scope, scope) != exact_status::ok)
        return;
    const khaoz::fp::FpScope fp;
    const auto x = footprint.lattice.slot_x * slot_cells_per_side;
    const auto z = footprint.lattice.slot_z * slot_cells_per_side;
    const auto tile = posed_box(fp, *lattice, {x, z, x + slot_cells_per_side, z + slot_cells_per_side});
    if (!tile || !scope.touches(*tile))
        return;
    std::vector<membership_rect> visible;
    for (const auto cell : footprint.slot_cells) {
        const auto corners = authored_cell(fp, *lattice, footprint.lattice, cell);
        if (const auto* polygon = std::get_if<cell_polygon>(&corners)) {
            const auto body = polygon_extent(*polygon);
            if (scope.touches(body))
                visible.push_back(body);
        }
    }
    if (visible.empty())
        return;
    for (const auto* bound : {&footprint.lower, &footprint.upper})
        if (bound->surface_id)
            require_bound(errors, view, whole, all, fp, id, *bound->surface_id, visible, *tile);
}

} // namespace map_window_oracle
