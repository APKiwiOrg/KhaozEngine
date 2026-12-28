#include "membership_demands.hpp"

#include "filled.hpp"
#include "map_text.hpp"
#include "membership_chain.hpp"
#include "membership_patch_geometry.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <bit>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

using enum membership_prepare_status;
const membership_prepare_failure precision{not_representable, {}};
const membership_prepare_failure posed{pose_not_built, {}};
const membership_prepare_failure capacity{capacity_exceeded, {}};

bool is_geometry(surface_role role) noexcept {
    return role == surface_role::support_floor || role == surface_role::ceiling;
}

std::optional<lattice_rect> patch_cells(const surface_patch_view& patch) noexcept {
    const auto origin_x = signed_product(patch.key.slot_x, slot_cells_per_side);
    const auto origin_z = signed_product(patch.key.slot_z, slot_cells_per_side);
    const auto& rect = patch.rectangle;
    const auto x0 = origin_x + int128{rect.min_x}, z0 = origin_z + int128{rect.min_z};
    const auto x1 = x0 + int128{rect.width}, z1 = z0 + int128{rect.depth};
    if (!fits_int64(origin_x) || !fits_int64(origin_z) || !fits_int64(x1) || !fits_int64(z1))
        return std::nullopt;
    return lattice_rect{low_int64(x0), low_int64(z0), low_int64(x1), low_int64(z1)};
}

membership_rect cell_extent(const std::array<exact_xz, 4>& corners) noexcept {
    const auto a = corners[0], c = corners[2];
    return {{a.x, std::min(a.z, c.z)}, {c.x, std::max(a.z, c.z)}};
}

std::optional<membership_prepare_failure> select_cells(const map_effective_view& view, const space_footprint& footprint,
                                                       const bound_ref& bound, membership_demands& plan,
                                                       std::vector<membership_cell_demand>& out,
                                                       std::size_t association_bytes,
                                                       membership_byte_refusal* byte_refusal) {
    if (bound.kind == bound_kind::open_top)
        return std::nullopt;
    auto id = bound.surface_id;
    if (bound.opening) {
        const auto source = view.record(*bound.opening);
        if (source.record != nullptr)
            if (const auto* opening = std::get_if<horizontal_opening>(&source.record->value))
                id = opening->patch.surface_id;
    }
    const auto* surface = id ? view.surface(*id) : nullptr;
    if (surface == nullptr || !is_geometry(static_cast<surface_role>(surface->ground.role)))
        return std::nullopt;
    const auto* lattice = view.surface(footprint.lattice.surface_id);
    if (lattice == nullptr)
        return membership_prepare_failure{invalid, {}};
    if (surface->pose || lattice->pose)
        return posed;

    std::vector<cell_mask> selected(view.reads.size());
    std::size_t count = 0;
    for (const auto slot : footprint.slot_cells) {
        const auto authored = authored_cell(*lattice, footprint.lattice, slot);
        const auto* vertices = std::get_if<std::array<exact_xz, 4>>(&authored);
        if (vertices == nullptr)
            return precision;
        const auto extent = cell_extent(*vertices);
        const auto covered = cell_range(surface->ground.frame, extent.minimum, extent.maximum);
        const auto* range = std::get_if<lattice_rect>(&covered);
        if (range == nullptr || range->min_x == std::numeric_limits<std::int64_t>::min() ||
            range->min_z == std::numeric_limits<std::int64_t>::min() ||
            range->max_x == std::numeric_limits<std::int64_t>::max() ||
            range->max_z == std::numeric_limits<std::int64_t>::max())
            return precision;
        const lattice_rect closed{range->min_x - 1, range->min_z - 1, range->max_x + 1, range->max_z + 1};
        const auto first = std::ranges::lower_bound(
            view.reads, patch_key_view{filled(id), std::numeric_limits<std::int64_t>::min(), floor_slot(closed.min_z)},
            [](patch_key_view a, patch_key_view b) { return key_compare(a, b) < 0; }, &space_patch_read::key);
        for (auto read = first; read != view.reads.end() && read->key.surface_id == filled(id) &&
                                read->key.slot_z <= floor_slot(closed.max_z - 1);
             ++read) {
            if (read->status != surface_patch_status::present || read->payload == nullptr ||
                read->key.slot_x < floor_slot(closed.min_x) || read->key.slot_x > floor_slot(closed.max_x - 1))
                continue;
            const auto cells = patch_cells(read->payload->data());
            if (!cells)
                return precision;
            const auto index = static_cast<std::size_t>(read - view.reads.begin());
            for (auto z = std::max(closed.min_z, cells->min_z); z < std::min(closed.max_z, cells->max_z); ++z)
                for (auto x = std::max(closed.min_x, cells->min_x); x < std::min(closed.max_x, cells->max_x); ++x) {
                    const auto cell = slot_cell(x, z);
                    if (selected[index].contains(cell))
                        continue;
                    const auto target = authored_cell(*surface, read->key, cell);
                    const auto* quad = std::get_if<std::array<exact_xz, 4>>(&target);
                    if (quad == nullptr)
                        return precision;
                    if (!extent.touches(cell_extent(*quad)))
                        continue;
                    constexpr auto stride = sizeof(membership_cell_demand);
                    if (count == association_bytes / stride - plan.associations) {
                        if (byte_refusal != nullptr)
                            *byte_refusal = membership_byte_request{stride, association_bytes % stride};
                        return capacity;
                    }
                    static_cast<void>(selected[index].add(cell));
                    ++count;
                }
        }
    }
    out.reserve(count);
    plan.associations += count;
    for (std::size_t read = 0; read < selected.size(); ++read)
        for (std::size_t row = 0; row < selected[read].rows.size(); ++row) {
            auto bits = selected[read].rows[row];
            while (bits != 0) {
                const auto column = static_cast<std::size_t>(std::countr_zero(bits));
                const auto slot = static_cast<std::int32_t>(row * 64 + column);
                static_cast<void>(plan.patches[read].cells.add(slot));
                plan.patches[read].used = true;
                out.push_back({read, slot});
                bits &= bits - 1;
            }
        }
    return std::nullopt;
}

std::optional<membership_prepare_failure> add_chain(const map_effective_view& view, record_ref reference,
                                                    membership_demands& plan,
                                                    std::span<cell_mask> portal_slots) noexcept {
    const auto lookup = view.record(reference);
    const auto* chain = lookup.record == nullptr ? nullptr : std::get_if<boundary_chain>(&lookup.record->value);
    if (chain == nullptr)
        return membership_prepare_failure{invalid, {}};
    const auto result = membership_chain_cells(view, *chain, chain->vertices);
    if (const auto* failure = std::get_if<membership_prepare_failure>(&result))
        return *failure;
    const auto& demand = *std::get_if<membership_chain_demand>(&result);
    if (demand.read) {
        auto& patch = plan.patches[*demand.read];
        patch.used = true;
        for (std::size_t row = 0; row < patch.cells.rows.size(); ++row) {
            patch.cells.rows[row] |= demand.cells.rows[row];
            if (!portal_slots.empty())
                portal_slots[*demand.read].rows[row] |= demand.cells.rows[row];
        }
    }
    return std::nullopt;
}

std::size_t count_slots(const cell_mask& mask) noexcept {
    std::size_t count = 0;
    for (const auto row : mask.rows)
        count += static_cast<std::size_t>(std::popcount(row));
    return count;
}

std::optional<membership_prepare_failure> count_planned_faces(const map_effective_view& view,
                                                              const membership_demands& plan,
                                                              membership_demand_counts& counts) noexcept {
    for (std::size_t read = 0; read < plan.patches.size(); ++read) {
        if (!plan.patches[read].used)
            continue;
        const auto& acquired = view.reads[read];
        const auto* surface = view.surface(acquired.key.surface_id);
        if (surface == nullptr || acquired.payload == nullptr)
            return membership_prepare_failure{invalid, {}};
        const auto& patch = acquired.payload->data();
        const auto& mask = plan.patches[read].cells;
        for (std::size_t row = 0; row < mask.rows.size(); ++row) {
            auto bits = mask.rows[row];
            while (bits != 0) {
                const auto column = static_cast<std::size_t>(std::countr_zero(bits));
                const auto slot = static_cast<std::int32_t>(row * 64 + column);
                bits &= bits - 1;
                const auto counted = count_acquired_cell_faces(surface->ground, patch, slot);
                const auto* faces = std::get_if<std::int64_t>(&counted);
                if (faces == nullptr)
                    return membership_prepare_failure{invalid, {}};
                const auto physical = static_cast<std::size_t>(*faces);
                counts.physical_faces += physical;
                if (surface->indoor)
                    counts.span_faces += 2 * physical;
                counts.face_free_target_slots += physical == 0;
                if (surface->pose &&
                    surface->ground.policy == static_cast<std::uint8_t>(presence_policy::legacy_tile_world)) {
                    const auto local = patch_coordinates(patch, slot);
                    if (patch_has_cell(patch, local)) {
                        const auto offset =
                            static_cast<std::size_t>(local.z) * static_cast<std::size_t>(patch.rectangle.width) +
                            static_cast<std::size_t>(local.x);
                        const auto& cell = patch.cells[offset];
                        if (cell.underlay == 0 || (cell.flags & cell_no_draw) != 0)
                            counts.chart_faces += 4;
                    }
                }
            }
        }
    }
    return std::nullopt;
}

} // namespace

membership_demand_result plan_membership_demands(const map_effective_view& view,
                                                 std::span<const topology_record* const> records,
                                                 std::size_t byte_limit, membership_demand_counts* counts,
                                                 membership_byte_refusal* byte_refusal) {
    constexpr auto patch_size = sizeof(membership_patch_demand) + sizeof(cell_mask);
    if (!reserve_membership_bytes(view.reads.size(), patch_size, byte_limit, byte_refusal))
        return capacity;
    const auto count = static_cast<std::size_t>(std::ranges::count_if(
        records, [](const topology_record* record) { return std::holds_alternative<space_footprint>(record->value); }));
    if (!reserve_membership_bytes(count, sizeof(membership_bound_demand), byte_limit, byte_refusal))
        return capacity;
    membership_demands plan;
    membership_demand_counts measured;
    plan.patches.resize(view.reads.size());
    plan.bounds.reserve(count);
    for (const auto* record : records) {
        const auto* footprint = std::get_if<space_footprint>(&record->value);
        if (footprint == nullptr)
            continue;
        auto& bounds = plan.bounds.emplace_back(membership_bound_demand{record, {}});
        if (auto failure =
                select_cells(view, *footprint, footprint->lower, plan, bounds.cells[0], byte_limit, byte_refusal))
            return *failure;
        if (auto failure =
                select_cells(view, *footprint, footprint->upper, plan, bounds.cells[1], byte_limit, byte_refusal))
            return *failure;
    }
    if (counts != nullptr)
        for (const auto& patch : plan.patches)
            measured.footprint_target_slots += count_slots(patch.cells);
    for (std::size_t read = 0; read < view.reads.size(); ++read) {
        const auto& row = view.reads[read];
        const auto* surface = view.surface(row.key.surface_id);
        if (row.status != surface_patch_status::present || row.payload == nullptr || surface == nullptr ||
            !surface->indoor)
            continue;
        const auto& patch = row.payload->data();
        const auto& rect = patch.rectangle;
        for (std::int32_t z = 0; z < rect.depth; ++z)
            for (std::int32_t x = 0; x < rect.width; ++x) {
                const auto& cell = patch.cells[static_cast<std::size_t>(z) * static_cast<std::size_t>(rect.width) +
                                               static_cast<std::size_t>(x)];
                if ((cell.flags & 2U) == 0)
                    continue;
                static_cast<void>(plan.patches[read].cells.add(slot_cell(rect.min_x + x, rect.min_z + z)));
                plan.patches[read].used = true;
                if (counts != nullptr)
                    ++measured.indoor_target_slots;
            }
    }
    std::vector<cell_mask> portal_slots(counts != nullptr ? view.reads.size() : 0);
    for (const auto* record : records) {
        const auto* portal = std::get_if<cave_portal>(&record->value);
        if (portal == nullptr || portal_uses_prism(*portal, records))
            continue;
        if (auto failure = add_chain(view, portal->band_bottom, plan, portal_slots))
            return *failure;
        if (portal->band_top)
            if (auto failure = add_chain(view, *portal->band_top, plan, portal_slots))
                return *failure;
    }
    for (const auto& patch : plan.patches)
        plan.cells += count_slots(patch.cells);
    if (counts != nullptr) {
        for (const auto& slots : portal_slots)
            measured.portal_target_slots += count_slots(slots);
        measured.unique_target_slots = plan.cells;
        measured.bound_associations = plan.associations;
        if (const auto failure = count_planned_faces(view, plan, measured))
            return *failure;
        *counts = measured;
    }
    return plan;
}

} // namespace khaoz::worlddata::map
