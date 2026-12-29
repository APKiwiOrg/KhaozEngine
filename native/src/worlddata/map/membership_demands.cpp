#include "membership_demands.hpp"

#include "membership_byte_sizes.hpp"

#include "common/fp_scope.hpp"
#include "filled.hpp"
#include "map_text.hpp"
#include "membership_chain.hpp"
#include "membership_patch_geometry.hpp"
#include "membership_work_limit.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <limits>
#include <map>
#include <memory>
#include <set>

namespace khaoz::worlddata::map {

static_assert(sizeof(membership_cell_demand) <= membership_byte_sizes::cell_demand);
static_assert(sizeof(membership_patch_demand) <= membership_byte_sizes::patch_demand);
static_assert(sizeof(cell_mask) <= membership_byte_sizes::cell_mask);
static_assert(!membership_byte_sizes::release_container_layout ||
              sizeof(membership_bound_demand) <= membership_byte_sizes::bound_demand);
static_assert(sizeof(std::string_view) <= membership_byte_sizes::id);
namespace {

using enum membership_prepare_status;
const membership_prepare_failure precision{not_representable, {}};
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

std::optional<membership_prepare_failure>
select_cells(const fp::FpScope& scope, const map_effective_view& view, const space_footprint& footprint,
             const bound_ref& bound, membership_demands& plan, std::vector<membership_cell_demand>& out,
             std::size_t& remaining, membership_byte_refusal* byte_refusal, std::int64_t& tested_cells) {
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
    if (!certified_membership_range(scope, *surface))
        return precision;

    const auto pose = pose_for(surface->pose);
    namespace charge = membership_byte_sizes;
    struct selected_patch {
        cell_mask cells;
        membership_patch_demand* demand;
    };
    static_assert(sizeof(selected_patch) <= charge::selected_patch);
    constexpr auto node_bytes = charge::rank + charge::selected_patch + charge::tree_links;
    if (!reserve_membership_bytes(1, node_bytes, remaining, byte_refusal))
        return capacity;
    std::map<std::size_t, selected_patch> selected;
    std::size_t count = 0;
    for (const auto slot : footprint.slot_cells) {
        const auto authored = authored_cell(scope, *lattice, footprint.lattice, slot);
        const auto* vertices = prepared_geometry_value(authored);
        if (vertices == nullptr)
            return precision;
        const auto extent = polygon_extent(*vertices);
        const auto covered =
            surface_cell_range(scope, surface->ground.frame, pose_ptr(pose), extent.minimum, extent.maximum);
        const auto* range = prepared_geometry_value(covered);
        if (range == nullptr || range->min_x == std::numeric_limits<std::int64_t>::min() ||
            range->min_z == std::numeric_limits<std::int64_t>::min() ||
            range->max_x == std::numeric_limits<std::int64_t>::max() ||
            range->max_z == std::numeric_limits<std::int64_t>::max())
            return precision;
        const lattice_rect closed{range->min_x - 1, range->min_z - 1, range->max_x + 1, range->max_z + 1};
        const auto left = floor_slot(closed.min_x), right = floor_slot(closed.max_x - 1);
        const auto bottom = floor_slot(closed.max_z - 1);
        const auto seek = [&](auto from, std::int64_t row) {
            return std::ranges::lower_bound(
                from, view.reads.end(), patch_key_view{surface->ground.id, left, row},
                [](patch_key_view a, patch_key_view b) { return key_compare(a, b) < 0; }, &space_patch_read::key);
        };
        for (auto read = seek(view.reads.begin(), floor_slot(closed.min_z));
             read != view.reads.end() && read->key.surface_id == surface->ground.id && read->key.slot_z <= bottom;) {
            if (read->key.slot_x > right) {
                if (read->key.slot_z == bottom)
                    break;
                read = seek(read + 1, read->key.slot_z + 1);
                continue;
            }
            if (read->key.slot_x < left) {
                read = seek(read + 1, read->key.slot_z);
                continue;
            }
            const auto& patch = *read++;
            if (patch.status != surface_patch_status::present || patch.payload == nullptr)
                continue;
            const auto cells = patch_cells(patch.payload->data());
            if (!cells)
                return precision;
            const auto index = static_cast<std::size_t>(&patch - view.reads.data());
            for (auto z = std::max(closed.min_z, cells->min_z); z < std::min(closed.max_z, cells->max_z); ++z)
                for (auto x = std::max(closed.min_x, cells->min_x); x < std::min(closed.max_x, cells->max_x); ++x) {
                    const auto cell = slot_cell(x, z);
                    if (const auto stopped = charge_membership_cell_test(tested_cells))
                        return membership_prepare_failure{capacity_exceeded, stopped->finding()};
                    const auto previous = selected.lower_bound(index);
                    const bool known = previous != selected.end() && previous->first == index;
                    if (known && previous->second.cells.contains(cell))
                        continue;
                    const auto target = authored_cell(scope, *surface, patch.key, cell);
                    const auto* quad = prepared_geometry_value(target);
                    if (quad == nullptr)
                        return precision;
                    if (!extent.touches(polygon_extent(*quad)) ||
                        ((surface->pose || lattice->pose) && !cells_touch(scope, *vertices, *quad)))
                        continue;
                    if (!reserve_membership_bytes(1, charge::cell_demand, remaining, byte_refusal))
                        return capacity;
                    auto target_patch = previous;
                    if (!known) {
                        if (!reserve_membership_bytes(1, node_bytes, remaining, byte_refusal))
                            return capacity;
                        auto* demand = plan.patches.touch(index, remaining, byte_refusal);
                        if (demand == nullptr)
                            return capacity;
                        target_patch = selected.emplace_hint(previous, index, selected_patch{{}, demand});
                    }
                    static_cast<void>(target_patch->second.cells.add(cell));
                    static_cast<void>(target_patch->second.demand->cells.add(cell));
                    ++count;
                }
        }
    }
    out.reserve(count);
    plan.associations += count;
    for (const auto& [read, patch] : selected)
        for (std::size_t row = 0; row < patch.cells.rows.size(); ++row) {
            auto bits = patch.cells.rows[row];
            while (bits != 0) {
                const auto column = static_cast<std::size_t>(std::countr_zero(bits));
                const auto slot = static_cast<std::int32_t>(row * 64 + column);
                out.push_back({read, slot});
                bits &= bits - 1;
            }
        }
    remaining += (selected.size() + 1) * node_bytes;
    return std::nullopt;
}

std::optional<membership_prepare_failure> add_chain(const map_effective_view& view, record_ref reference,
                                                    membership_demands& plan, bool track_portals,
                                                    std::size_t& remaining, membership_byte_refusal* refusal) {
    const auto lookup = view.record(reference);
    const auto* chain = lookup.record == nullptr ? nullptr : std::get_if<boundary_chain>(&lookup.record->value);
    if (chain == nullptr)
        return membership_prepare_failure{invalid, {}};
    const auto result = membership_chain_cells(view, *chain, chain->vertices);
    if (const auto* failure = std::get_if<membership_prepare_failure>(&result))
        return *failure;
    const auto& demand = *std::get_if<membership_chain_demand>(&result);
    if (demand.read) {
        auto* patch = plan.patches.touch(*demand.read, remaining, refusal);
        if (patch == nullptr)
            return capacity;
        if (track_portals && !patch->portal_slots) {
            if (!reserve_membership_bytes(1, membership_byte_sizes::cell_mask, remaining, refusal))
                return capacity;
            patch->portal_slots = std::make_unique<cell_mask>();
        }
        for (std::size_t row = 0; row < patch->cells.rows.size(); ++row) {
            patch->cells.rows[row] |= demand.cells.rows[row];
            if (patch->portal_slots)
                patch->portal_slots->rows[row] |= demand.cells.rows[row];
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

std::optional<membership_prepare_failure> count_planned_faces(const map_effective_view& view, membership_demands& plan,
                                                              membership_demand_counts& counts) {
    for (auto& [read, planned] : plan.patches) {
        const auto& acquired = view.reads[read];
        const auto* surface = view.surface(acquired.key.surface_id);
        if (surface == nullptr || acquired.payload == nullptr)
            return membership_prepare_failure{invalid, {}};
        const auto& patch = acquired.payload->data();
        const auto& mask = planned.cells;
        for (std::size_t row = 0; row < mask.rows.size(); ++row) {
            auto bits = mask.rows[row];
            while (bits != 0) {
                const auto column = static_cast<std::size_t>(std::countr_zero(bits));
                const auto slot = static_cast<std::int32_t>(row * 64 + column);
                bits &= bits - 1;
                const auto counted = count_acquired_cell_faces(surface->ground, patch, slot);
                const auto* faces = prepared_geometry_value(counted);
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
                            planned.chart_faces += 4;
                    }
                }
            }
        }
        counts.chart_faces += planned.chart_faces;
    }
    plan.extra_faces = counts.span_faces + counts.chart_faces;
    return std::nullopt;
}

} // namespace

membership_patch_demand* membership_patch_demands::touch(std::size_t read, std::size_t& remaining,
                                                         membership_byte_refusal* refusal) {
    static_assert(sizeof(table) <= membership_byte_sizes::tree_head);
    if (!rows_) {
        if (!reserve_membership_bytes(1, table_bytes, remaining, refusal))
            return nullptr;
        rows_ = std::make_unique<table>();
    }
    const auto at = rows_->lower_bound(read);
    if (at != rows_->end() && at->first == read)
        return &at->second;
    if (!reserve_membership_bytes(1, row_bytes, remaining, refusal))
        return nullptr;
    return &rows_->try_emplace(at, read)->second;
}

membership_patch_demands::iterator membership_patch_demands::release(iterator row, std::size_t& remaining) {
    remaining += row_bytes;
    return rows_->erase(row);
}

void membership_patch_demands::release_all(std::size_t& remaining) noexcept {
    remaining += bytes();
    rows_.reset();
}

bool certified_membership_range(const fp::FpScope& scope, const effective_surface& surface) noexcept {
    if (!surface.pose)
        return true;
    const auto unit = surface.ground.frame.lattice.cell_unit_metres;
    exact_value size;
    return exact_value::make(unit.numerator, unit.denominator, size) == exact_status::ok &&
           size.to_double(scope) * surface.pose->scale >= 4.0 / pose_quantum &&
           std::abs(surface.pose->x) <= pose_world_limit && std::abs(surface.pose->z) <= pose_world_limit;
}

membership_demand_result plan_membership_demands(const map_effective_view& view,
                                                 std::span<const topology_record* const> records,
                                                 std::size_t byte_limit, membership_demand_counts* counts,
                                                 membership_byte_refusal* byte_refusal) {
    const fp::FpScope scope;
    const auto count = static_cast<std::size_t>(std::ranges::count_if(
        records, [](const topology_record* record) { return std::holds_alternative<space_footprint>(record->value); }));
    if (!reserve_membership_bytes(count, membership_byte_sizes::bound_demand, byte_limit, byte_refusal))
        return capacity;
    membership_demands plan;
    membership_demand_counts measured;
    std::int64_t tested_cells = 0;
    plan.bounds.reserve(count);
    for (const auto* record : records) {
        const auto* footprint = std::get_if<space_footprint>(&record->value);
        if (footprint == nullptr)
            continue;
        auto& bounds = plan.bounds.emplace_back(membership_bound_demand{record, {}});
        if (auto failure = select_cells(scope, view, *footprint, footprint->lower, plan, bounds.cells[0], byte_limit,
                                        byte_refusal, tested_cells))
            return *failure;
        if (auto failure = select_cells(scope, view, *footprint, footprint->upper, plan, bounds.cells[1], byte_limit,
                                        byte_refusal, tested_cells))
            return *failure;
    }
    if (counts != nullptr)
        for (const auto& [read, patch] : plan.patches)
            measured.footprint_target_slots += count_slots(patch.cells);
    for (std::size_t read = 0; read < view.reads.size(); ++read) {
        const auto& row = view.reads[read];
        const auto* surface = view.surface(row.key.surface_id);
        if (row.status != surface_patch_status::present || row.payload == nullptr || surface == nullptr ||
            !surface->indoor)
            continue;
        const auto& patch = row.payload->data();
        const auto& rect = patch.rectangle;
        membership_patch_demand* demand = nullptr;
        for (std::int32_t z = 0; z < rect.depth; ++z)
            for (std::int32_t x = 0; x < rect.width; ++x) {
                const auto& cell = patch.cells[static_cast<std::size_t>(z) * static_cast<std::size_t>(rect.width) +
                                               static_cast<std::size_t>(x)];
                if ((cell.flags & 2U) == 0)
                    continue;
                if (demand == nullptr)
                    demand = plan.patches.touch(read, byte_limit, byte_refusal);
                if (demand == nullptr)
                    return capacity;
                static_cast<void>(demand->cells.add(slot_cell(rect.min_x + x, rect.min_z + z)));
                if (counts != nullptr)
                    ++measured.indoor_target_slots;
            }
    }
    const bool has_portals = std::ranges::any_of(
        records, [](const auto* record) { return std::holds_alternative<cave_portal>(record->value); });
    if (has_portals) {
        auto remaining = byte_limit;
        if (!reserve_membership_bytes(portal_prism_spaces::count(records), membership_byte_sizes::id, remaining,
                                      byte_refusal))
            return capacity;
        plan.prisms.build(records);
        constexpr auto band_node_bytes = membership_byte_sizes::record_reference + membership_byte_sizes::tree_links;
        if (!reserve_membership_bytes(1, band_node_bytes, remaining, byte_refusal))
            return capacity;
        std::set<record_ref, record_reference_less> planned_bands;
        const auto once = [&](record_ref band) -> std::optional<membership_prepare_failure> {
            const auto at = planned_bands.lower_bound(band);
            if (at != planned_bands.end() && compare_record_ref(*at, band) == 0)
                return std::nullopt;
            if (!reserve_membership_bytes(1, band_node_bytes, remaining, byte_refusal))
                return capacity;
            planned_bands.emplace_hint(at, band);
            ++measured.resolved_bands;
            return add_chain(view, band, plan, counts != nullptr, remaining, byte_refusal);
        };
        for (const auto* record : records) {
            const auto* portal = std::get_if<cave_portal>(&record->value);
            if (portal == nullptr || plan.prisms.contains_endpoint(*portal))
                continue;
            if (auto failure = once(portal->band_bottom))
                return *failure;
            if (portal->band_top)
                if (auto failure = once(*portal->band_top))
                    return *failure;
        }
    }
    for (auto& [read, patch] : plan.patches) {
        plan.cells += count_slots(patch.cells);
        if (patch.portal_slots) {
            measured.portal_target_slots += count_slots(*patch.portal_slots);
            patch.portal_slots.reset();
        }
    }
    if (const auto failure = count_planned_faces(view, plan, measured))
        return *failure;
    if (counts != nullptr) {
        measured.unique_target_slots = plan.cells;
        measured.bound_associations = plan.associations;
        *counts = measured;
    }
    return plan;
}

} // namespace khaoz::worlddata::map
