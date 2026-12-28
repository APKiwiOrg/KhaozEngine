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

struct opening_demand {
    const topology_record* record;
    std::size_t read;
    cell_mask slots;
};

static_assert(sizeof(opening_demand) <= membership_byte_sizes::opening_demand);

std::size_t slot_count(const cell_mask& mask) noexcept {
    std::size_t count = 0;
    for (const auto bits : mask.rows)
        count += static_cast<std::size_t>(std::popcount(bits));
    return count;
}

} // namespace

membership_opening_result prepare_openings(const fp::FpScope& scope, const map_effective_view& view,
                                           std::span<const topology_record* const> records,
                                           const membership_inventory& inventory, const membership_demands& demands,
                                           const membership_cells& cells, membership_prepare_limits& limits,
                                           membership_face_allowance* faces, membership_geometry_counts* counts) {
    const auto total = static_cast<std::size_t>(std::ranges::count_if(
        records, [](const topology_record* row) { return std::holds_alternative<horizontal_opening>(row->value); }));
    auto available = limits.bytes;
    if (!reserve_membership_bytes(total, membership_byte_sizes::opening_demand, available, limits.byte_refusal))
        return capacity;
    std::vector<opening_demand> selected;
    selected.reserve(total);
    for (const auto* row : records) {
        const auto* opening = std::get_if<horizontal_opening>(&row->value);
        if (opening == nullptr)
            continue;
        const auto* patch = view.read(opening->patch);
        if (patch == nullptr)
            return bad;
        const auto read = static_cast<std::size_t>(patch - view.reads.data());
        if (cells.patch(read).rank != no_membership_cell)
            selected.push_back({row, read, {}});
    }

    std::ranges::sort(selected, std::less{}, &opening_demand::record);
    for (const auto& space : demands.bounds) {
        const auto& footprint = std::get<space_footprint>(space.footprint->value);
        const std::array bounds{footprint.lower.opening, footprint.upper.opening};
        for (std::size_t i = 0; i < bounds.size(); ++i) {
            if (!bounds[i])
                continue;
            const auto* opening = view.record(*bounds[i]).record;
            const auto row = std::ranges::lower_bound(selected, opening, std::less{}, &opening_demand::record);
            if (row == selected.end() || row->record != opening)
                continue;
            for (const auto& demand : space.cells[i])
                if (row->read == demand.read)
                    static_cast<void>(row->slots.add(demand.slot));
        }
    }

    std::size_t sets = 0;
    for (auto& row : selected) {
        const auto& record = std::get<horizontal_opening>(row.record->value);
        cell_mask allowed;
        for (const auto slot : record.slot_cells)
            if (!allowed.add(slot))
                return bad;
        for (std::size_t i = 0; i < row.slots.rows.size(); ++i)
            row.slots.rows[i] &= allowed.rows[i];
        sets += slot_count(row.slots);
    }
    std::ranges::sort(selected, [](const auto& a, const auto& b) {
        const auto order = ordinal_compare(a.record->id, b.record->id);
        return order == 0 ? a.read < b.read : order < 0;
    });
    if (!reserve_membership_bytes(sets, membership_byte_sizes::opening, available, limits.byte_refusal) ||
        (faces == nullptr && sets > limits.faces / 4))
        return capacity;
    if (faces == nullptr) {
        limits.faces -= 4 * sets;
        available += total * membership_byte_sizes::opening_demand;
    }
    std::vector<membership_opening> result;
    result.reserve(sets);
    for (const auto& plane : selected) {
        if (faces != nullptr) {
            const auto count = slot_count(plane.slots);
            if (count != 0)
                if (const auto failure = faces->reserve(4 * count))
                    return *failure;
        }
        const auto& validated = filled(inventory.patches[plane.read]);
        const auto pose = pose_for(view.surface(validated.surface().id)->pose);
        const auto anchored = submission_anchor_of(validated);
        const auto* anchor = std::get_if<submission_anchor>(&anchored);
        if (anchor == nullptr)
            return precision;
        const membership_patch_geometry geometry(scope, validated, *anchor);
        const auto flip = validated.surface().frame.lattice.rows == row_direction::positive_z;
        for (std::size_t row = 0; row < 64; ++row) {
            auto bits = plane.slots.rows[row];
            while (bits != 0) {
                const auto x = static_cast<std::size_t>(std::countr_zero(bits));
                bits &= bits - 1;
                const auto slot = static_cast<std::int32_t>(row * 64 + x);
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
    }
    limits.bytes = faces == nullptr ? available : available + total * membership_byte_sizes::opening_demand;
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
