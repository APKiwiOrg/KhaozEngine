#include "membership_bounds.hpp"

#include "membership_byte_sizes.hpp"

#include "membership_patch_geometry.hpp"
#include "space_geometry.hpp"
#include "space_links.hpp"

#include <algorithm>
#include <optional>
#include <set>

namespace khaoz::worlddata::map {

static_assert(sizeof(membership_bound_plan) <= membership_byte_sizes::bound);
static_assert(sizeof(cell_polygon) <= membership_byte_sizes::cell_polygon);
namespace {

using enum membership_prepare_status;
const membership_prepare_failure bad{invalid, {}};
const membership_prepare_failure capacity{capacity_exceeded, {}};
const membership_prepare_failure precision{not_representable, {}};

bool same_bound(const bound_ref& a, const bound_ref& b) noexcept {
    return a.kind == b.kind && a.surface_id == b.surface_id &&
           (a.opening && b.opening ? a.opening->id == b.opening->id && a.opening->anchor == b.opening->anchor
                                   : a.opening.has_value() == b.opening.has_value());
}

bool floor_kind(bound_kind kind) noexcept {
    return kind == bound_kind::legacy_exterior_v1 || kind == bound_kind::support_floor;
}

membership_status classification_status(lower_cell_kind kind) noexcept {
    switch (kind) {
    case lower_cell_kind::physical:
    case lower_cell_kind::legacy_non_capture:
        return membership_status::resolved;
    case lower_cell_kind::invalid_recipe:
        return membership_status::invalid;
    default:
        return membership_status::missing_geometry;
    }
}

/// The ceiling patches that one bound has met. Their number stays below the limit, however many the window holds.
struct ceiling_patch_checks {
    static constexpr std::size_t row_bytes = membership_byte_sizes::rank + membership_byte_sizes::tree_links;

    std::size_t limit;
    std::size_t& bytes;
    membership_byte_refusal* byte_refusal;
    membership_geometry_counts* counts;
    const membership_inventory& inventory;
    std::optional<std::set<std::size_t>> met = {};
};

std::variant<membership_status, membership_prepare_failure> ceiling_cell(const fp::FpScope& scope,
                                                                         const map_effective_view& view,
                                                                         const effective_surface& surface,
                                                                         exact_xz point, ceiling_patch_checks& checks) {
    const auto found = cells_at(scope, surface, point);
    const auto* candidates = prepared_geometry_value(found);
    if (candidates == nullptr)
        return membership_status::not_representable;
    if (candidates->data().empty())
        return membership_status::missing_geometry;
    const auto cell = candidates->data().front();
    const auto key = patch_for_cell(surface.ground.id, cell);
    const auto acquired = view.patch(key);
    if (acquired.status != surface_patch_status::present || acquired.payload == nullptr)
        return membership_status::missing_geometry;
    const auto& patch = acquired.payload->data();
    const auto local = patch_coordinates(patch, slot_cell(cell.x, cell.z));
    if (!patch_has_cell(patch, local))
        return membership_status::missing_geometry;
    const auto read = static_cast<std::size_t>(view.read(key) - view.reads.data());
    if (!checks.met) {
        // MSVC gives an empty set a node of its own.
        if (!reserve_membership_bytes(1, ceiling_patch_checks::row_bytes, checks.bytes, checks.byte_refusal))
            return capacity;
        checks.met.emplace();
    }
    const auto at = checks.met->lower_bound(read);
    if (at == checks.met->end() || *at != read) {
        if (checks.met->size() >= checks.limit)
            return membership_status::capacity_exceeded;
        if (!checks.inventory.ground(view, read)) {
            const auto validated = validate_ground(surface.ground, *acquired.payload);
            if (const auto* detail = std::get_if<refusal>(&validated)) {
                space_refusal reason{detail->reason};
                reason.detail = *detail;
                return membership_prepare_failure{invalid, reason};
            }
            if (checks.counts != nullptr)
                ++checks.counts->ceiling_validations;
        }
        if (!reserve_membership_bytes(1, ceiling_patch_checks::row_bytes, checks.bytes, checks.byte_refusal))
            return capacity;
        checks.met->insert(at, read);
        if (checks.counts != nullptr)
            ++checks.counts->ceiling_read_writes;
    }
    return patch_present(patch, local) ? membership_status::resolved : membership_status::missing_geometry;
}

membership_bound_plan classify_bound(const map_effective_view& view, const topology_record& row, const bound_ref& bound,
                                     const topology_record* opening, const cell_mask& opening_cells, std::size_t rank,
                                     const membership_cell_product& cell,
                                     std::span<const membership_opening> openings) {
    const auto& footprint = *std::get_if<space_footprint>(&row.value);
    const bool lower = same_bound(footprint.lower, bound);
    membership_bound_plan plan;
    plan.cell = rank;
    plan.counts_again = opening == nullptr && bound.opening.has_value();
    if (!lower && bound.kind == bound_kind::legacy_exterior_v1) {
        plan.status = membership_status::invalid;
        return plan;
    }
    const auto& read = view.reads[cell.demand.read];
    const auto& patch = read.payload->data();
    const auto loc = patch_coordinates(patch, cell.demand.slot);
    if (lower && floor_kind(bound.kind)) {
        const auto coord = demand_coordinates(patch.key, cell.demand.slot);
        if (!coord) {
            plan.status = membership_status::not_representable;
            return plan;
        }
        const auto classified = classify_lower_cell(view, row.id, footprint, *coord);
        require_memory(classified.failure);
        plan.status = classification_status(classified.kind);
        plan.legacy = classified.tag.has_value();
        plan.validates_patch = plan.status == membership_status::resolved;
        return plan;
    }
    if (opening == nullptr && (lower || bound.kind != bound_kind::ceiling)) {
        plan.status = membership_status::invalid;
        return plan;
    }
    plan.validates_patch = !lower;
    if (opening != nullptr) {
        const auto& source = *std::get_if<horizontal_opening>(&opening->value);
        if (source.patch != patch.key || !opening_cells.contains(cell.demand.slot))
            return plan;
        plan.opening = find_opening(openings, *opening, rank);
    } else if (!patch_present(patch, loc)) {
        return plan;
    }
    plan.status = membership_status::resolved;
    plan.validates_patch = true;
    return plan;
}

std::optional<membership_prepare_failure>
build_bound(const fp::FpScope& scope, const map_effective_view& view, const topology_record& row,
            const bound_ref& bound, std::span<const membership_cell_demand> demands, const membership_cells& cells,
            std::span<const membership_opening> openings, const membership_inventory& inventory, std::size_t& bytes,
            membership_bound_table& into, membership_byte_refusal* byte_refusal, membership_geometry_counts* counts) {
    if (bound.kind == bound_kind::open_top) {
        into.absent.status = membership_status::resolved;
        return std::nullopt;
    }
    auto id = bound.surface_id;
    const topology_record* referenced_opening = nullptr;
    if (bound.opening) {
        const auto found = view.record(*bound.opening);
        if (found.record != nullptr)
            if (const auto* record = std::get_if<horizontal_opening>(&found.record->value)) {
                id = record->patch.surface_id;
                referenced_opening = found.record;
            }
    }
    const auto& footprint = std::get<space_footprint>(row.value);
    into.surface = id ? view.surface(*id) : nullptr;
    if (into.surface == nullptr) {
        if (same_bound(footprint.lower, bound) && floor_kind(bound.kind)) {
            const auto classified = classify_lower_cell(view, row.id, footprint, {});
            require_memory(classified.failure);
            into.absent.status = classification_status(classified.kind);
        } else if (bound.kind == bound_kind::legacy_exterior_v1) {
            into.absent.status = membership_status::invalid;
        }
        return std::nullopt;
    }
    const auto* planned = into.surface;
    if (bound.kind == bound_kind::ceiling && bound.surface_id) {
        const auto ceiling = *bound.surface_id;
        planned = view.surface(ceiling);
        if (planned == nullptr && !demands.empty()) {
            space_refusal reason{refusal_reason::reference_missing};
            reason.detail.surface_id(ceiling);
            return membership_prepare_failure{invalid, reason};
        }
    }
    if (!reserve_membership_bytes(demands.size(), membership_byte_sizes::bound, bytes, byte_refusal))
        return capacity;
    into.by_cell.reserve(demands.size());
    const bool lower = same_bound(footprint.lower, bound);
    const auto* opening = bound.kind == bound_kind::horizontal_opening ? referenced_opening : nullptr;
    cell_mask opening_cells;
    if (opening != nullptr)
        for (const auto slot : std::get<horizontal_opening>(opening->value).slot_cells)
            static_cast<void>(opening_cells.add(slot));
    ceiling_patch_checks checks{cells.patch_count() + 1, bytes, byte_refusal, counts, inventory};
    for (const auto demand : demands) {
        const auto rank = cells.find(demand);
        if (rank == no_membership_cell)
            return bad;
        if (bound.kind == bound_kind::horizontal_opening && opening == nullptr) {
            if (!bound.opening) {
                space_refusal reason{refusal_reason::schema_value_required};
                reason.detail.record_id(row.id).field_path(lower ? "Lower.Opening" : "Upper.Opening");
                reason.space_id = footprint.space.id;
                return membership_prepare_failure{invalid, reason};
            }
            return membership_prepare_failure{
                invalid, record_refusal(*bound.opening, view.record(*bound.opening), "MapHorizontalOpening")};
        }
        // Only an opening face may take its surface from the opening. A missing floor is classified below.
        if (!bound.surface_id && bound.kind != bound_kind::horizontal_opening &&
            !(lower ? floor_kind(bound.kind) : bound.kind == bound_kind::legacy_exterior_v1)) {
            space_refusal reason{refusal_reason::schema_value_required};
            reason.detail.record_id(row.id).field_path(lower ? "Lower.SurfaceId" : "Upper.SurfaceId");
            reason.space_id = footprint.space.id;
            return membership_prepare_failure{invalid, reason};
        }
        const auto& cell = cells.rows()[rank];
        membership_bound_plan plan;
        if (!lower && bound.kind == bound_kind::ceiling && planned != cell.surface) {
            const auto checked = ceiling_cell(scope, view, *planned, cell.centre, checks);
            if (const auto* failure = std::get_if<membership_prepare_failure>(&checked))
                return *failure;
            plan.status = std::get<membership_status>(checked);
            plan.cell = rank;
            plan.validates_patch = true;
            if (plan.status == membership_status::resolved && referenced_opening != nullptr)
                plan.opening = find_opening(openings, *referenced_opening, rank);
            plan.counts_again = bound.opening.has_value() && plan.opening == no_membership_cell;
        } else {
            plan = classify_bound(view, row, bound, opening, opening_cells, rank, cell, openings);
        }
        if (plan.status == membership_status::not_representable)
            return precision;
        if (counts != nullptr && plan.status != membership_status::resolved)
            ++counts->failed_bound_associations;
        into.by_cell.push_back(plan);
    }
    if (checks.met)
        bytes += (checks.met->size() + 1) * ceiling_patch_checks::row_bytes;
    return std::nullopt;
}

} // namespace

const membership_bound_plan& membership_bound_table::plan(const fp::FpScope& scope, const map_effective_view& view,
                                                          const membership_cells& cells,
                                                          exact_xz point) const noexcept {
    if (surface == nullptr)
        return absent;
    const auto cell = cells.find(scope, view, *surface, point);
    const auto found = std::ranges::lower_bound(by_cell, cell, {}, &membership_bound_plan::cell);
    return found == by_cell.end() || found->cell != cell ? absent : *found;
}

bool membership_footprint::contains(const fp::FpScope& scope, exact_xz point) const noexcept {
    const auto* footprint = std::get_if<space_footprint>(&record->value);
    if (footprint == nullptr)
        return false;
    lattice_cell cell{};
    if (!lattice->pose && cell_under(lattice->ground.frame, point, cell) == exact_status::ok)
        return patch_for_cell(lattice->ground.id, cell) == footprint->lattice &&
               std::ranges::binary_search(footprint->slot_cells, slot_cell(cell.x, cell.z));
    return std::ranges::any_of(
        polygons, [&](const cell_polygon& polygon) { return surface_contains(scope, polygon, point, true); });
}

membership_footprint_result prepare_footprint(const fp::FpScope& scope, const map_effective_view& view,
                                              const membership_bound_demand& demand, const membership_cells& cells,
                                              std::span<const membership_opening> openings,
                                              const membership_inventory& inventory, std::size_t& bytes,
                                              membership_byte_refusal* byte_refusal,
                                              membership_geometry_counts* counts) {
    const auto& footprint = std::get<space_footprint>(demand.footprint->value);
    const auto* surface = view.surface(footprint.lattice.surface_id);
    if (surface == nullptr)
        return bad;
    if (!reserve_membership_bytes(footprint.slot_cells.size(), membership_byte_sizes::cell_polygon, bytes,
                                  byte_refusal))
        return capacity;
    membership_footprint prepared{demand.footprint, surface, {}, {}};
    prepared.polygons.reserve(footprint.slot_cells.size());
    for (const auto slot : footprint.slot_cells) {
        const auto result = authored_cell(scope, *surface, footprint.lattice, slot);
        const auto* points = prepared_geometry_value(result);
        if (points == nullptr)
            return precision;
        prepared.polygons.push_back(*points);
    }
    if (counts != nullptr) {
        const auto polygons = prepared.polygons.size();
        counts->unique_footprint_polygons += polygons;
        counts->polygons += polygons;
        counts->polygon_corners += 4 * polygons;
    }
    if (const auto failure = build_bound(scope, view, *demand.footprint, footprint.lower, demand.cells[0], cells,
                                         openings, inventory, bytes, prepared.bounds[0], byte_refusal, counts))
        return *failure;
    if (const auto failure = build_bound(scope, view, *demand.footprint, footprint.upper, demand.cells[1], cells,
                                         openings, inventory, bytes, prepared.bounds[1], byte_refusal, counts))
        return *failure;
    return prepared;
}

} // namespace khaoz::worlddata::map
