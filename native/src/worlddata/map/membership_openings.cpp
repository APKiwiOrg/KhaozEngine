#include "membership_openings.hpp"

#include "filled.hpp"
#include "map_text.hpp"
#include "membership_patch_geometry.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <bit>
#include <functional>

namespace khaoz::worlddata::map {
namespace {

using enum membership_prepare_status;
const membership_prepare_failure bad{invalid, {}};
const membership_prepare_failure capacity{capacity_exceeded, {}};
const membership_prepare_failure precision{not_representable, {}};

struct mask_by_opening {
    struct entry {
        const topology_record* record;
        std::size_t read;
        cell_mask mask;
    };

    std::vector<entry> rows;

    [[nodiscard]] entry* find(const topology_record* record) noexcept {
        const auto found = std::ranges::lower_bound(rows, record, std::less{}, &entry::record);
        return found != rows.end() && found->record == record ? &*found : nullptr;
    }

    void collect(const map_effective_view& view, const membership_demands& demands) {
        std::ranges::sort(rows, std::less{}, &entry::record);
        for (const auto& space : demands.bounds) {
            const auto& footprint = std::get<space_footprint>(space.footprint->value);
            const std::array bounds{footprint.lower.opening, footprint.upper.opening};
            for (std::size_t i = 0; i < bounds.size(); ++i) {
                if (!bounds[i])
                    continue;
                auto* row = find(view.record(*bounds[i]).record);
                if (row == nullptr)
                    continue;
                for (const auto& demand : space.cells[i])
                    if (row->read == demand.read)
                        static_cast<void>(row->mask.add(demand.slot));
            }
        }
    }
};

struct opening_demand {
    const topology_record* record;
    std::size_t read;
    cell_mask slots;
    std::size_t count;
};

} // namespace

membership_opening_result prepare_openings(const fp::FpScope& scope, const map_effective_view& view,
                                           std::span<const topology_record* const> records,
                                           const membership_inventory& inventory, const membership_demands& demands,
                                           const membership_cells& cells, membership_prepare_limits& limits,
                                           membership_face_allowance* faces) {
    const auto total = static_cast<std::size_t>(std::ranges::count_if(
        records, [](const topology_record* row) { return std::holds_alternative<horizontal_opening>(row->value); }));
    constexpr auto workspace = sizeof(opening_demand) + sizeof(mask_by_opening::entry);
    if (total > limits.bytes / workspace)
        return capacity;
    mask_by_opening requested;
    requested.rows.reserve(total);
    for (const auto* row : records) {
        const auto* opening = std::get_if<horizontal_opening>(&row->value);
        if (opening == nullptr)
            continue;
        const auto* read = view.read(opening->patch);
        if (read == nullptr)
            return bad;
        requested.rows.push_back({row, static_cast<std::size_t>(read - view.reads.data()), {}});
    }
    requested.collect(view, demands);
    std::vector<opening_demand> selected;
    selected.reserve(total);
    std::size_t sets = 0;
    for (const auto* row : records) {
        const auto* record = std::get_if<horizontal_opening>(&row->value);
        if (record == nullptr)
            continue;
        const auto* request = requested.find(row);
        const auto read = request->read;
        if (cells.patch(read).rank == no_membership_cell)
            continue;
        cell_mask allowed;
        for (const auto slot : record->slot_cells)
            if (!allowed.add(slot))
                return bad;
        cell_mask mask;
        for (std::size_t i = 0; i < mask.rows.size(); ++i)
            mask.rows[i] = allowed.rows[i] & request->mask.rows[i];
        std::size_t count = 0;
        for (const auto bits : mask.rows)
            count += static_cast<std::size_t>(std::popcount(bits));
        sets += count;
        selected.push_back({row, read, mask, count});
    }
    if (sets > (limits.bytes - total * workspace) / sizeof(membership_opening) || sets > limits.faces / 4)
        return capacity;
    limits.bytes -= sets * sizeof(membership_opening);
    limits.faces -= 4 * sets;
    std::vector<membership_opening> result;
    result.reserve(sets);
    for (const auto& plane : selected) {
        if (faces != nullptr && plane.count != 0)
            if (const auto failure = faces->reserve(4 * plane.count))
                return *failure;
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
                const auto status =
                    prepare_triangles(scope, std::span{triangles}.first(count), limits.bytes, prepared.triangles);
                if (status != complete)
                    return membership_prepare_failure{status, {}};
            }
        }
    }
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
