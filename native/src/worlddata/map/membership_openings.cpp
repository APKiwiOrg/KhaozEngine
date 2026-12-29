#include "membership_openings.hpp"

#include "membership_byte_sizes.hpp"

#include "filled.hpp"
#include "map_text.hpp"
#include "membership_patch_geometry.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <bit>
#include <functional>

namespace khaoz::worlddata::map {

static_assert(!membership_byte_sizes::release_container_layout ||
              sizeof(membership_opening) <= membership_byte_sizes::opening);
namespace {

using enum membership_prepare_status;
const membership_prepare_failure bad{invalid, {}};
const membership_prepare_failure capacity{capacity_exceeded, {}};
const membership_prepare_failure precision{not_representable, {}};

struct opening_plane {
    const topology_record* record;
    std::size_t read;
};

struct opening_cell {
    std::size_t plane;
    std::int32_t slot;

    auto operator<=>(const opening_cell&) const noexcept = default;
};

static_assert(sizeof(opening_plane) <= membership_byte_sizes::opening_plane);
static_assert(sizeof(opening_cell) <= membership_byte_sizes::opening_cell);

bool plane_before(const opening_plane& a, const opening_plane& b) noexcept {
    if (const auto order = ordinal_compare(a.record->id, b.record->id); order != 0)
        return order < 0;
    return a.read != b.read ? a.read < b.read : std::less{}(a.record, b.record);
}

/// Hands every cell that a bound asks of an opening to visit, repeats included.
template <typename Visit>
void visit_opening_cells(const map_effective_view& view, const membership_demands& demands,
                         std::span<const opening_plane> planes, Visit visit) {
    for (const auto& space : demands.bounds) {
        const auto& footprint = std::get<space_footprint>(space.footprint->value);
        const std::array bounds{footprint.lower.opening, footprint.upper.opening};
        for (std::size_t i = 0; i < bounds.size(); ++i) {
            const auto* record = bounds[i] ? view.record(filled(bounds[i])).record : nullptr;
            const auto* opening = record == nullptr ? nullptr : std::get_if<horizontal_opening>(&record->value);
            const auto* patch = opening == nullptr ? nullptr : view.read(opening->patch);
            if (patch == nullptr)
                continue;
            const opening_plane wanted{record, static_cast<std::size_t>(patch - view.reads.data())};
            const auto plane = std::ranges::lower_bound(planes, wanted, plane_before);
            if (plane == planes.end() || plane->record != record)
                continue;
            for (const auto& demand : space.cells[i])
                if (demand.read == wanted.read)
                    visit(opening_cell{static_cast<std::size_t>(plane - planes.begin()), demand.slot});
        }
    }
}

} // namespace

membership_opening_result prepare_openings(const fp::FpScope& scope, const map_effective_view& view,
                                           std::span<const topology_record* const> records,
                                           const membership_inventory& inventory, const membership_demands& demands,
                                           const membership_cells& cells, membership_prepare_limits& limits,
                                           membership_face_allowance* faces, membership_geometry_counts* counts) {
    const auto total = static_cast<std::size_t>(std::ranges::count_if(
        records, [](const topology_record* row) { return std::holds_alternative<horizontal_opening>(row->value); }));
    namespace charge = membership_byte_sizes;
    auto available = limits.bytes;
    if (!reserve_membership_bytes(total, charge::opening_plane, available, limits.byte_refusal))
        return capacity;
    std::vector<opening_plane> planes;
    planes.reserve(total);
    for (const auto* row : records) {
        const auto* opening = std::get_if<horizontal_opening>(&row->value);
        if (opening == nullptr)
            continue;
        const auto* patch = view.read(opening->patch);
        if (patch == nullptr)
            return bad;
        const auto read = static_cast<std::size_t>(patch - view.reads.data());
        if (cells.has_patch(read))
            planes.push_back({row, read});
    }
    std::ranges::sort(planes, plane_before);

    std::size_t asked = 0;
    visit_opening_cells(view, demands, planes, [&](opening_cell) { ++asked; });
    if (!reserve_membership_bytes(asked, charge::opening_cell, available, limits.byte_refusal))
        return capacity;
    std::vector<opening_cell> selected;
    selected.reserve(asked);
    visit_opening_cells(view, demands, planes, [&](opening_cell cell) { selected.push_back(cell); });
    std::ranges::sort(selected);
    std::size_t sets = 0;
    auto next = selected.begin();
    for (std::size_t plane = 0; plane < planes.size(); ++plane) {
        cell_mask allowed;
        for (const auto slot : std::get<horizontal_opening>(planes[plane].record->value).slot_cells)
            if (!allowed.add(slot))
                return bad;
        for (; next != selected.end() && next->plane == plane; ++next)
            if (allowed.contains(next->slot) && (sets == 0 || selected[sets - 1] != *next))
                selected[sets++] = *next;
    }
    selected.resize(sets);
    if (!reserve_membership_bytes(sets, charge::opening, available, limits.byte_refusal) ||
        (faces == nullptr && sets > limits.faces / 4))
        return capacity;
    if (faces == nullptr)
        limits.faces -= 4 * sets;
    std::vector<membership_opening> result;
    result.reserve(sets);
    for (auto first = selected.begin(); first != selected.end();) {
        const auto last =
            std::find_if(first, selected.end(), [&](const auto& cell) { return cell.plane != first->plane; });
        const auto& plane = planes[first->plane];
        if (faces != nullptr)
            if (const auto failure = faces->reserve(4 * static_cast<std::uint64_t>(last - first)))
                return *failure;
        const auto checked = inventory.ground(view, plane.read);
        const auto& validated = filled(checked);
        const auto pose = pose_for(view.surface(validated.surface().id)->pose);
        const auto anchored = submission_anchor_of(validated);
        const auto* anchor = prepared_geometry_value(anchored);
        if (anchor == nullptr)
            return precision;
        const membership_patch_geometry geometry(scope, validated, *anchor);
        const auto flip = validated.surface().frame.lattice.rows == row_direction::positive_z;
        for (; first != last; ++first) {
            const auto slot = first->slot;
            const auto cell = cells.find({plane.read, slot});
            if (cell == no_membership_cell)
                return bad;
            std::array<membership_parent_vertices, max_cell_triangles> parents;
            std::size_t count = 0;
            if (!geometry.parents(patch_coordinates(validated.patch(), slot), parents, count))
                return precision;
            std::array<std::array<exact_point, 3>, max_cell_triangles> triangles;
            for (std::size_t i = 0; i < count; ++i) {
                const auto& p = parents[i].corners;
                const auto& b = p[flip ? 2 : 1];
                const auto& c = p[flip ? 1 : 2];
                if (!membership_normal(scope, p[0], b, c, true))
                    return precision;
                triangles[i] = {p[0].exact, b.exact, c.exact};
                if (!place_triangle(scope, pose_ptr(pose), triangles[i]))
                    return precision;
            }
            auto& prepared = result.emplace_back(membership_opening{plane.record, cell, {}});
            const auto status = prepare_triangles(scope, std::span{triangles}.first(count), available,
                                                  prepared.triangles, limits.byte_refusal);
            if (status != complete)
                return membership_prepare_failure{status, {}};
            if (counts != nullptr) {
                counts->opening_faces += count;
                counts->opening_triangles += count;
                counts->face_key_rows += count;
                counts->triangles += count;
            }
        }
    }
    limits.bytes = available + total * charge::opening_plane + asked * charge::opening_cell;
    return result;
}

std::size_t find_opening(std::span<const membership_opening> openings, const topology_record& opening,
                         std::size_t cell) noexcept {
    const auto at = std::ranges::lower_bound(
        openings, std::pair{opening.id, cell},
        [](const auto& a, const auto& b) {
            const auto order = ordinal_compare(a.first, b.first);
            return order == 0 ? a.second < b.second : order < 0;
        },
        [](const auto& row) { return std::pair{row.record->id, row.cell}; });
    return at != openings.end() && at->record == &opening && at->cell == cell
               ? static_cast<std::size_t>(at - openings.begin())
               : no_membership_cell;
}

} // namespace khaoz::worlddata::map
