#include "plant_space.hpp"

#include "ground_lattice.hpp"
#include "map_text.hpp"
#include "membership_chain.hpp"
#include "membership_cold_geometry.hpp"
#include "plant_pose_geometry.hpp"
#include "support_reach.hpp"
#include "support_selection.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <cstdlib>
#include <limits>
#include <map>
#include <new>
#include <set>
#include <string>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

plant_status status_of(membership_status status) noexcept {
    switch (status) {
    case membership_status::missing_geometry:
    case membership_status::context_unprepared:
        return plant_status::unavailable;
    case membership_status::ambiguous:
        return plant_status::ambiguous;
    case membership_status::capacity_exceeded:
        return plant_status::capacity_exceeded;
    case membership_status::not_representable:
        return plant_status::not_representable;
    default:
        return plant_status::invalid;
    }
}

plant_status status_of(support_status status) noexcept {
    switch (status) {
    case support_status::no_support:
        return plant_status::missing_support;
    case support_status::missing_geometry:
    case support_status::context_unprepared:
        return plant_status::unavailable;
    case support_status::ambiguous:
        return plant_status::ambiguous;
    case support_status::capacity_exceeded:
        return plant_status::capacity_exceeded;
    case support_status::not_representable:
        return plant_status::not_representable;
    default:
        return plant_status::invalid;
    }
}

/// MapFoliageSupport.Classify for a refusal of the preparation, which is not what a point's query would report.
plant_failure preparation_failure(const membership_cold_failure& failure) noexcept {
    if (failure.out_of_memory())
        return plant_allocation_failure();
    const auto& reason = failure.reason();
    if (reason && reason->detail.operation().view() == "Freeze" &&
        (reason->detail.reason == refusal_reason::value_outside_range ||
         reason->detail.reason == refusal_reason::value_nonfinite))
        return plant_status::invalid;
    if (!reason || failure.status() == membership_status::capacity_exceeded ||
        failure.status() == membership_status::not_representable)
        return status_of(failure.status());
    const auto& detail = reason->detail;
    const bool unread = detail.reason == refusal_reason::patch_unavailable && detail.record_id().view().empty();
    return detail.operation().view() == "PrepareBounds" || unread ? plant_status::unavailable : plant_status::invalid;
}

/// The demands of one chunk in MapFoliageCandidateSupport.Context's order. It stops at the first one it cannot name,
/// which wins over a full budget.
struct demand_list {
    const fp::FpScope& scope;
    const map_effective_view& view;
    exact_xz minimum;
    exact_xz maximum;
    std::vector<membership_bound_request> rows;
    std::optional<plant_status> stopped;
    std::set<record_ref, record_reference_less> bands{};
    std::map<std::size_t, cell_mask> band_slots{};
    std::size_t resolved_bands = 0;

    [[nodiscard]] std::optional<lattice_rect> range(const effective_surface& surface) {
        const auto pose = pose_for(surface.pose);
        const auto found = surface_cell_range(scope, surface.ground.frame, pose_ptr(pose), minimum, maximum);
        if (const auto* cells = prepared_geometry_value(found);
            cells && cells->min_x != std::numeric_limits<std::int64_t>::min() &&
            cells->min_z != std::numeric_limits<std::int64_t>::min())
            return *cells;
        stopped = plant_status::not_representable;
        return std::nullopt;
    }

    [[nodiscard]] static bool addressable(patch_key_view key) noexcept {
        constexpr auto limit = static_cast<std::int64_t>(std::uint64_t{1} << 55U);
        return key.slot_x > -limit && key.slot_x < limit && key.slot_z > -limit && key.slot_z < limit;
    }

    void surface(const effective_surface& of) {
        const auto cells = range(of);
        if (!cells)
            return;
        const auto first = std::ranges::lower_bound(
            view.reads, of.ground.id, [](std::string_view a, std::string_view b) { return ordinal_compare(a, b) < 0; },
            [](const auto& row) { return row.key.surface_id; });
        for (auto it = first; it != view.reads.end() && it->key.surface_id == of.ground.id; ++it) {
            const auto& read = *it;
            const auto i = static_cast<std::size_t>(&read - view.reads.data());
            if (read.status != surface_patch_status::present || read.payload == nullptr)
                continue;
            if (!addressable(read.key)) {
                stopped = plant_status::not_representable;
                return;
            }
            const auto px = read.key.slot_x * slot_cells_per_side, pz = read.key.slot_z * slot_cells_per_side;
            const auto x0 = std::max(cells->min_x - 1, px), z0 = std::max(cells->min_z - 1, pz);
            const auto x1 = std::min(cells->max_x, px + slot_cells_per_side - 1);
            const auto z1 = std::min(cells->max_z, pz + slot_cells_per_side - 1);
            for (auto z = z0; z <= z1; ++z)
                for (auto x = x0; x <= x1; ++x)
                    rows.push_back({{i, slot_cell(x, z)}, {}});
        }
    }

    void opening(record_ref reference, const horizontal_opening& of) {
        const auto* target = view.surface(of.patch.surface_id);
        if (target == nullptr) {
            stopped = plant_status::invalid;
            return;
        }
        const auto cells = range(*target);
        if (!cells)
            return;
        if (!addressable(of.patch)) {
            stopped = plant_status::not_representable;
            return;
        }
        const auto* read = view.read(of.patch);
        for (const auto slot : of.slot_cells) {
            const auto x = of.patch.slot_x * slot_cells_per_side + slot % slot_cells_per_side;
            const auto z = of.patch.slot_z * slot_cells_per_side + slot / slot_cells_per_side;
            if (x < cells->min_x - 1 || x > cells->max_x || z < cells->min_z - 1 || z > cells->max_z)
                continue;
            if (read == nullptr) {
                stopped = plant_status::unavailable;
                return;
            }
            rows.push_back({{static_cast<std::size_t>(read - view.reads.data()), slot}, reference});
        }
    }

    /// The source cells of each segment of a band. A segment without its patch is left to the point's own refusal.
    void band(record_ref reference) {
        if (!bands.insert(reference).second)
            return;
        ++resolved_bands;
        const auto found = view.record(reference);
        const auto* chain = found.record == nullptr ? nullptr : std::get_if<boundary_chain>(&found.record->value);
        if (chain == nullptr)
            return;
        for (std::size_t i = 0; i + 1 < chain->vertices.size(); ++i) {
            const auto cells = membership_chain_cells(view, *chain, chain->vertices.subspan(i, 2));
            if (const auto* failure = std::get_if<membership_prepare_failure>(&cells)) {
                if (failure->status() != membership_prepare_status::not_representable)
                    continue;
                stopped = plant_status::not_representable;
                return;
            }
            const auto& demand = std::get<membership_chain_demand>(cells);
            if (!demand.read)
                continue;
            auto& kept = band_slots[*demand.read];
            for (std::size_t row = 0; row < demand.cells.rows.size(); ++row) {
                auto fresh = demand.cells.rows[row] & ~kept.rows[row];
                kept.rows[row] |= fresh;
                while (fresh != 0) {
                    const auto column = static_cast<std::size_t>(std::countr_zero(fresh));
                    const auto slot = static_cast<std::int32_t>(row * 64 + column);
                    rows.push_back({{*demand.read, slot}, {}});
                    fresh &= fresh - 1;
                }
            }
        }
    }
};

} // namespace

std::variant<plant_bounds, plant_failure> prepare_plant_bounds(const fp::FpScope& scope,
                                                               const membership_cold_view& input,
                                                               plant_exact_rect bounds, std::size_t faces,
                                                               std::size_t* compiled_faces) {
    const auto& effective = input.source();
    std::set<std::string_view> bounding;
    for (const auto* row : input.footprints()) {
        const auto& footprint = std::get<space_footprint>(row->value);
        if (footprint.lower.surface_id)
            bounding.insert(*footprint.lower.surface_id);
        if (footprint.upper.surface_id)
            bounding.insert(*footprint.upper.surface_id);
    }
    demand_list demands{scope, input.indexed(), bounds.minimum, bounds.maximum, {}, {}};
    for (const auto& surface : effective.surfaces) {
        const bool floor = surface.ground.role == static_cast<std::uint8_t>(surface_role::support_floor);
        if (!demands.stopped && (floor || surface.indoor || bounding.contains(surface.ground.id)))
            demands.surface(surface);
    }
    std::vector<std::pair<const space_record_read*, const horizontal_opening*>> openings;
    for (const auto& row : effective.records) {
        const auto found = input.indexed().record(row.reference);
        if (found.record != nullptr)
            if (const auto* opening = std::get_if<horizontal_opening>(&found.record->value))
                openings.emplace_back(&row, opening);
    }
    std::ranges::sort(openings, [](const auto& a, const auto& b) {
        const auto by_id = ordinal_compare(a.first->reference.id, b.first->reference.id);
        return by_id == 0 ? a.first < b.first : by_id < 0;
    });
    for (const auto& [row, opening] : openings)
        if (!demands.stopped)
            demands.opening(row->reference, *opening);
    for (const auto* row : input.portals()) {
        const auto& portal = std::get<cave_portal>(row->value);
        if (!demands.stopped)
            demands.band(portal.band_bottom);
        if (!demands.stopped && portal.band_top)
            demands.band(*portal.band_top);
    }

    const auto patches = static_cast<std::size_t>(effective.scope.limits.candidate_patches);
    auto prepared = membership_bound_context::prepare(effective, demands.rows,
                                                      {patches, faces, compiled_faces, demands.stopped.has_value()});
    if (const auto* failure = std::get_if<membership_cold_failure>(&prepared)) {
        const auto refused = preparation_failure(*failure);
        if (refused.refusal || refused.status != plant_status::capacity_exceeded)
            return refused;
        // The released stream goes on after a full budget, so a fault of a later patch or demand still wins.
        membership_patch_validation validated;
        validated.reset(effective.reads.size());
        for (const auto& demand : demands.rows) {
            const auto later = validate_membership_patch(input.indexed(), effective.reads[demand.cell.read].key,
                                                         validated, patches, "PrepareBounds");
            if (const auto* fault = std::get_if<membership_cold_failure>(&later))
                return preparation_failure(*fault);
        }
        return demands.stopped.value_or(refused.status);
    }
    if (demands.stopped)
        return *demands.stopped;
    return plant_bounds{std::move(std::get<membership_bound_context>(prepared)), demands.resolved_bands};
}

struct plant_space::state {
    explicit state(const map_effective_view& effective) : view(effective) {}

    membership_cold_view view;
    membership_bound_context context;
    std::string binding;
    std::string_view owner;
    /// The owners of the rooms by id, up to the first room whose owner is refused.
    std::set<std::string_view> rooms;
    std::optional<plant_status> refused_room;
    std::size_t resolved_bands = 0;
    float reference_y = 0;
    float search_below = 0;
    float search_above = 0;
};

std::variant<plant_space, plant_failure> plant_space::prepare(const fp::FpScope& scope, const plant_chunk_view& chunk,
                                                              exact_xz minimum, exact_xz maximum,
                                                              std::size_t faces) try {
    const auto& effective = *chunk.effective;
    const auto& support = chunk.layer->support;
    auto made = std::make_shared<state>(effective);
    const auto& input = made->view;
    made->binding = support.id;
    made->reference_y = support.reference_y;
    made->search_below = support.search_below;
    made->search_above = support.search_above;

    std::vector<record_ref> records;
    records.reserve(effective.records.size());
    for (const auto& entry : effective.records)
        records.push_back(entry.reference);
    std::ranges::stable_sort(records, ordinal_less{}, [](record_ref reference) { return reference.id; });
    for (const auto reference : records) {
        const auto found = input.indexed().record(reference);
        if (found.record == nullptr)
            continue;
        const auto* space = std::get_if<space_record>(&found.record->value);
        if (space == nullptr || space->kind != space_kind::room)
            continue;
        // Only the indoor rule asks for a room's owner, so a fault waits until a point does.
        try {
            const auto owner = support_owner(input, reference);
            if (!made->refused_room)
                made->rooms.insert(owner);
        } catch (const membership_cold_failure& failure) {
            const auto refused = preparation_failure(failure);
            if (refused.refusal)
                return refused;
            if (!made->refused_room)
                made->refused_room = refused.status;
        }
    }
    const bool bound_space = support.kind == foliage::support_kind::space;
    const auto anchor = std::ranges::find_if(records, [&](record_ref reference) { return reference.id == support.id; });
    if (bound_space && (input.spaces().find(support.id) == no_space || anchor == records.end()))
        return plant_status::unavailable;

    auto bounds = prepare_plant_bounds(scope, input, {minimum, maximum}, faces);
    if (const auto* failure = std::get_if<plant_failure>(&bounds))
        return *failure;
    auto& ready = std::get<plant_bounds>(bounds);
    made->resolved_bands = ready.resolved_bands;
    made->context = std::move(ready.context);
    if (bound_space)
        made->owner = support_owner(input, *anchor);
    return plant_space(std::move(made));
} catch (const membership_cold_failure& failure) {
    return preparation_failure(failure);
} catch (const std::bad_alloc&) {
    return plant_allocation_failure();
}

std::optional<plant_cell_proof> plant_space::cell_proof(const fp::FpScope& scope, const effective_surface& surface,
                                                        const foliage::binding& binding,
                                                        plant_exact_rect window) const {
    return plant_cell_proof::create(scope, state_->view, state_->context, surface, binding, window);
}

plant_space_choice plant_space::bound(const fp::FpScope& scope, exact_xz point, plant_worker& worker,
                                      plant_cell_probe probe) const {
    const auto& input = state_->view;
    plant_space_choice choice;
    exact_point world{point.x, {}, point.z};
    support_request request;
    if (exact_value::from_single(state_->reference_y, world.y) != exact_status::ok) {
        choice.status = plant_status::not_representable;
        return choice;
    }
    request.point = cold_presentation(scope, input.source().scope, world);
    request.space = state_->binding;
    request.step_up = state_->search_above;
    request.drop_down = state_->search_below;
    if (worker.cell_metrics != nullptr)
        ++worker.cell_metrics->questions;
    if (probe.constant()) {
        if (worker.cell_metrics != nullptr)
            ++worker.cell_metrics->hits;
        return {plant_status::complete, probe.cell.patch, probe.cell.slot, probe.cell.patch.surface_id, probe.space()};
    }
    const auto selected = select_support(input, request, false, world, &state_->context);
    const auto& result = selected.result;
    require_memory(result);
    probe.remember(result, worker.cell_metrics);
    if (result.status() == support_status::supported && result.face) {
        choice.patch = result.face->patch;
        choice.slot_cell = result.face->cell;
        choice.owner = result.face->owner;
        choice.space = result.space;
        return choice;
    }
    if (result.status() == support_status::legacy_fallback && result.legacy) {
        choice.patch = result.legacy->patch;
        choice.slot_cell = static_cast<std::uint16_t>(result.legacy->slot);
        choice.owner = result.legacy->patch.surface_id;
        choice.space = result.space;
        return choice;
    }
    if (result.status() != support_status::no_support) {
        choice.status = status_of(result.status());
        return choice;
    }
    // Inside the bound space's column there is no support, outside it there is no sample.
    query_cold_membership(input, request.point, world, {}, &state_->context, true, false, worker.scratch,
                          worker.result);
    require_memory(worker.result.observation);
    const auto found = worker.result.observation.status();
    if (found != membership_status::resolved && found != membership_status::outside) {
        choice.status = status_of(found);
        return choice;
    }
    if (std::ranges::any_of(worker.result.column, [&](const auto& part) { return part.owner == state_->owner; }))
        choice.status = plant_status::missing_support;
    return choice;
}

plant_occupied_space plant_space::occupied(const fp::FpScope& scope, exact_xz point, float height, plant_worker& worker,
                                           plant_cell_probe probe) const {
    if (worker.cell_metrics != nullptr)
        ++worker.cell_metrics->questions;
    if (probe.constant()) {
        if (worker.cell_metrics != nullptr)
            ++worker.cell_metrics->hits;
        return {plant_status::complete, probe.space()};
    }
    const auto& input = state_->view;
    exact_point world{point.x, {}, point.z};
    support_request request;
    request.point = cold_presentation(scope, input.source().scope, world);
    request.surface = state_->binding;
    const auto selected = select_support(input, request, true, world, &state_->context);
    require_memory(selected.result);
    probe.remember(selected.result, worker.cell_metrics);
    if (selected.result.status() == support_status::supported)
        return {plant_status::complete, selected.result.space};
    if (selected.result.status() != support_status::no_support)
        return {status_of(selected.result.status()), {}};
    if (exact_value::from_single(height, world.y) != exact_status::ok)
        return {plant_status::not_representable, {}};
    query_cold_membership(input, cold_presentation(scope, input.source().scope, world), world, {}, &state_->context,
                          false, false, worker.scratch, worker.result);
    const auto& seen = worker.result.observation;
    require_memory(seen);
    if (seen.status() == membership_status::resolved)
        return {plant_status::complete, seen.space};
    if (seen.status() == membership_status::outside)
        return {};
    return {status_of(seen.status()), {}};
}

plant_target plant_space::target(const fp::FpScope& scope, const foliage::binding& of, exact_xz point) const {
    const auto& input = state_->view;
    const auto& effective = input.indexed();
    const bool named = of.kind == foliage::support_kind::surface;
    exact_point world{point.x, {}, point.z};
    support_request request;
    if (!named && exact_value::from_single(of.reference_y, world.y) != exact_status::ok)
        return {plant_status::not_representable, {}};
    request.point = cold_presentation(scope, effective.scope, world);
    if (named) {
        request.surface = of.id;
    } else {
        request.space = of.id;
        request.step_up = of.search_above;
        request.drop_down = of.search_below;
    }
    const auto selected = select_support(input, request, named, world, &state_->context);
    const auto& result = selected.result;
    require_memory(result);
    if (result.status() == support_status::supported && result.face)
        return {plant_status::complete, result.face->owner};
    if (result.status() == support_status::legacy_fallback && result.legacy)
        return {plant_status::complete, result.legacy->patch.surface_id};
    if (result.status() != support_status::no_support)
        return {status_of(result.status()), {}};
    // A logical fallback cell has its surface as owner although no selection ever supports it.
    const auto* surface = named ? effective.surface(of.id) : nullptr;
    if (surface == nullptr || surface->ground.role != static_cast<std::uint8_t>(surface_role::support_floor))
        return {};
    const auto unit = surface->ground.frame.lattice.cell_unit_metres;
    exact_value size;
    if (exact_value::make(unit.numerator, unit.denominator, size) != exact_status::ok)
        return {plant_status::not_representable, {}};
    const plant_grid_coordinates grid(scope, *surface, size.to_single());
    const auto at = grid.locate({point.x.to_single(), point.z.to_single()});
    const auto column = at.column, row = at.row;
    if (column == std::numeric_limits<std::int64_t>::min() || column == std::numeric_limits<std::int64_t>::max() ||
        row == std::numeric_limits<std::int64_t>::min() || row == std::numeric_limits<std::int64_t>::max())
        return {};
    const patch_key_view key{surface->ground.id, floor_slot(column), floor_slot(row)};
    const auto found = effective.patch(key);
    if (found.payload == nullptr)
        return {};
    const auto& data = found.payload->data();
    const auto local_x = column - key.slot_x * slot_cells_per_side - data.rectangle.min_x;
    const auto local_z = row - key.slot_z * slot_cells_per_side - data.rectangle.min_z;
    if (local_x < 0 || local_z < 0 || local_x >= data.rectangle.width || local_z >= data.rectangle.depth)
        return {};
    const auto index = static_cast<std::size_t>(local_z * data.rectangle.width + local_x);
    if ((data.presence[index / 64] >> (index % 64) & 1U) == 0)
        return {};
    const auto checked = validate_ground(surface->ground, *found.payload);
    if (const auto* valid = prepared_geometry_value(checked); valid && valid->fallback(data.cells[index]))
        return {plant_status::complete, surface->ground.id};
    return {};
}

std::size_t plant_space::face_count() const noexcept { return state_->context.face_count(); }

std::size_t plant_space::resolved_bands() const noexcept { return state_->resolved_bands; }

std::variant<bool, plant_status> plant_space::indoor(std::string_view space) const {
    if (state_->rooms.contains(space))
        return true;
    if (state_->refused_room)
        return *state_->refused_room;
    return false;
}

} // namespace khaoz::worlddata::map
