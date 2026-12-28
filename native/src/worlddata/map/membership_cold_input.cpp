#include "membership_cold_input.hpp"

#include "filled.hpp"
#include "membership_chain.hpp"
#include "membership_patch_geometry.hpp"
#include "space_geometry.hpp"
#include "space_links.hpp"

#include <algorithm>
#include <bit>

namespace khaoz::worlddata::map {
namespace {

using enum membership_status;
using enum refusal_reason;
const membership_cold_failure precision{not_representable, {}};
const membership_cold_failure posed{pose_not_built, {}};

bool same_bound(const bound_ref& a, const bound_ref& b) noexcept {
    return a.kind == b.kind && a.surface_id == b.surface_id &&
           (a.opening && b.opening ? compare_record_ref(*a.opening, *b.opening) == 0 : !a.opening && !b.opening);
}

membership_cold_failure bound_field(const topology_record& row, const space_footprint& footprint,
                                    std::string_view field) noexcept {
    space_refusal error{schema_value_required};
    error.detail.record_id(row.id).field_path(field);
    error.space_id = footprint.space.id;
    return {missing_geometry, error};
}

space_refusal bound_cell_refusal(const topology_record& row, patch_key_view patch, std::int32_t slot,
                                 refusal_reason reason = space_coverage_missing_bound) noexcept {
    space_refusal error{reason};
    error.detail.record_id(row.id).patch(patch).slot_cell(slot);
    return error;
}

membership_cold_failure bad_span(const topology_record& record, std::optional<patch_key_view> patch) noexcept {
    space_refusal error{geometry_vertex_sequence_invalid};
    error.detail.record_id(record.id).field_path("Vertices");
    if (patch)
        error.detail.patch(*patch);
    return {invalid, error};
}

using bound_result = std::variant<membership_context_bound, membership_cold_failure>;

bound_result plan_bound(const map_effective_view& view, const topology_record& row, const bound_ref& bound,
                        exact_xz point, membership_patch_validation& validated,
                        const membership_bound_context* shared) {
    const auto& footprint = std::get<space_footprint>(row.value);
    const bool lower = same_bound(bound, footprint.lower);
    if (!lower && bound.kind == bound_kind::open_top)
        return membership_context_bound{};
    if (!lower && bound.kind == bound_kind::legacy_exterior_v1)
        return membership_cold_failure{invalid, {}};
    const bool physical_lower =
        lower && (bound.kind == bound_kind::support_floor || bound.kind == bound_kind::legacy_exterior_v1);
    const auto* surface = bound.surface_id ? view.surface(*bound.surface_id) : nullptr;
    if (physical_lower && surface == nullptr) {
        const auto classification = classify_lower_cell(view, row.id, footprint, {});
        return membership_cold_failure{classification.kind == lower_cell_kind::invalid_recipe ? invalid
                                                                                              : missing_geometry,
                                       classification.failure};
    }
    const horizontal_opening* opening = nullptr;
    if (bound.kind == bound_kind::horizontal_opening) {
        if (!bound.opening)
            return bound_field(row, footprint, lower ? "Lower.Opening" : "Upper.Opening");
        const auto found = cold_record(view, *bound.opening, "MapHorizontalOpening");
        if (const auto* failure = std::get_if<membership_cold_failure>(&found))
            return *failure;
        opening = &std::get<horizontal_opening>(std::get<const topology_record*>(found)->value);
        surface = view.surface(opening->patch.surface_id);
    }
    if (surface == nullptr) {
        if (!bound.surface_id && opening == nullptr)
            return bound_field(row, footprint, lower ? "Lower.SurfaceId" : "Upper.SurfaceId");
        space_refusal error{reference_missing};
        error.detail.surface_id(opening == nullptr ? filled(bound.surface_id) : opening->patch.surface_id);
        return membership_cold_failure{missing_geometry, error};
    }
    const auto found_cell = cold_cell(*surface, point);
    if (const auto* failure = std::get_if<membership_cold_failure>(&found_cell))
        return *failure;
    const auto cell = std::get<lattice_cell>(found_cell);
    const auto key = patch_for_cell(surface->ground.id, cell);
    const auto slot = slot_cell(cell.x, cell.z);
    std::optional<space_legacy_tag> legacy;
    if (physical_lower) {
        const auto classified = classify_lower_cell(view, row.id, footprint, cell);
        if (classified.kind == lower_cell_kind::invalid_recipe)
            return membership_cold_failure{invalid, classified.failure};
        if (classified.kind != lower_cell_kind::physical && classified.kind != lower_cell_kind::legacy_non_capture) {
            if (classified.failure)
                return membership_cold_failure{missing_geometry, classified.failure};
            if (classified.kind == lower_cell_kind::known_hole &&
                view.patch(key).status == surface_patch_status::known_empty) {
                auto error = bound_cell_refusal(row, key, slot, patch_unavailable);
                error.patch_status = surface_patch_status::known_empty;
                return membership_cold_failure{missing_geometry, error};
            }
            return membership_cold_failure{missing_geometry, bound_cell_refusal(row, key, slot)};
        }
        legacy = classified.tag;
    } else if (opening == nullptr && (lower || bound.kind != bound_kind::ceiling)) {
        return membership_cold_failure{invalid, {}};
    }
    const auto acquired = view.patch(key);
    if (acquired.status != surface_patch_status::present || acquired.payload == nullptr) {
        auto error = bound_cell_refusal(row, key, slot, patch_unavailable);
        error.patch_status = acquired.status;
        return membership_cold_failure{missing_geometry, error};
    }
    const auto& patch = acquired.payload->data();
    const auto local = patch_coordinates(patch, slot);
    if (!patch_has_cell(patch, local))
        return membership_cold_failure{missing_geometry, bound_cell_refusal(row, key, slot)};
    const auto read = static_cast<std::size_t>(view.read(key) - view.reads.data());
    if (shared == nullptr) {
        const auto& limits = view.scope.limits;
        const auto max_patches = limits.refinement
                                     ? std::min(limits.refinement->context_patches, limits.candidate_patches)
                                     : limits.candidate_patches;
        auto checked =
            validate_membership_patch(view, key, validated, static_cast<std::size_t>(max_patches), "ValidatedPatch");
        if (const auto* failure = std::get_if<membership_cold_failure>(&checked))
            return *failure;
    } else if (shared->validated(read) == nullptr) {
        return unprepared_membership(view, {read, slot}, "ValidatedPatch");
    }
    if (opening != nullptr) {
        if (opening->patch != key || std::ranges::find(opening->slot_cells, slot) == opening->slot_cells.end()) {
            auto error = bound_cell_refusal(row, key, slot, space_opening_ownership_invalid);
            error.related_record_id = filled(bound.opening).id;
            return membership_cold_failure{missing_geometry, error};
        }
        if (patch_present(patch, local)) {
            space_refusal error{space_opening_cells_invalid};
            error.detail.patch(key).slot_cell(slot).field_path("SlotCells");
            return membership_cold_failure{missing_geometry, error};
        }
    } else if (!patch_present(patch, local)) {
        return membership_cold_failure{missing_geometry, bound_cell_refusal(row, key, slot)};
    }
    return membership_context_bound{membership_bound_request{{read, slot}, bound.opening}, legacy};
}

using chain_result = std::variant<std::size_t, membership_cold_failure>;

chain_result demand_chain(const fp::FpScope& fp, const map_effective_view& view, record_ref ref, exact_xz point,
                          membership_cold_plan& out, const membership_bound_context* shared) {
    const auto previous =
        std::ranges::find_if(out.chains, [&](const auto& row) { return compare_record_ref(row.reference, ref) == 0; });
    if (previous != out.chains.end())
        return static_cast<std::size_t>(previous - out.chains.begin());
    const auto found = cold_record(view, ref, "MapBoundaryChain");
    if (const auto* failure = std::get_if<membership_cold_failure>(&found))
        return *failure;
    const auto* row = std::get<const topology_record*>(found);
    const auto& chain = std::get<boundary_chain>(row->value);
    for (std::size_t i = 1; i < chain.vertices.size(); ++i) {
        const auto first = cold_vertex(view, chain.vertices[i - 1].vertex);
        if (const auto* failure = std::get_if<membership_cold_failure>(&first))
            return *failure;
        const auto second = cold_vertex(view, chain.vertices[i].vertex);
        if (const auto* failure = std::get_if<membership_cold_failure>(&second))
            return *failure;
        const auto end = std::get<exact_xz>(second);
        if (!on_segment(fp, point, std::get<exact_xz>(first), end) || (end == point && i + 1 < chain.vertices.size()))
            continue;
        const auto segment = chain.vertices.subspan(i - 1, 2);
        membership_cold_chain prepared{ref, row, segment, out.chain_cells.size(), 0};
        const auto demand_result = membership_chain_cells(view, chain, segment);
        if (const auto* error = std::get_if<membership_prepare_failure>(&demand_result)) {
            if (error->status == membership_prepare_status::not_representable)
                return precision;
            space_refusal detail{patch_unavailable};
            const auto& source = filled(chain.source_patch);
            detail.detail.record_id(row->id).patch(source);
            detail.patch_status = view.patch(source).status;
            return membership_cold_failure{missing_geometry, detail};
        }
        const auto& demand = std::get<membership_chain_demand>(demand_result);
        if (demand.read) {
            if (shared == nullptr) {
                const auto& scope_limits = view.scope.limits;
                const auto max_patches = scope_limits.refinement ? std::min(scope_limits.candidate_patches,
                                                                            scope_limits.refinement->context_patches)
                                                                 : scope_limits.candidate_patches;
                auto checked = validate_membership_patch(view, view.reads[*demand.read].key, out.validated,
                                                         static_cast<std::size_t>(max_patches), "ValidatedPatch");
                if (const auto* failure = std::get_if<membership_cold_failure>(&checked))
                    return *failure;
            } else if (shared->validated(*demand.read) == nullptr) {
                return unprepared_membership(view, {*demand.read, 0}, "ValidatedPatch");
            }
            for (std::size_t z = 0; z < demand.cells.rows.size(); ++z) {
                auto bits = demand.cells.rows[z];
                while (bits != 0) {
                    const auto slot =
                        static_cast<std::int32_t>(z * 64 + static_cast<std::size_t>(std::countr_zero(bits)));
                    const membership_cell_demand cell{*demand.read, slot};
                    out.chain_cells.push_back(cell);
                    out.demands.push_back({cell, {}});
                    bits &= bits - 1;
                }
            }
        }
        prepared.cell_count = out.chain_cells.size() - prepared.first_cell;
        out.chains.push_back(prepared);
        return out.chains.size() - 1;
    }
    return bad_span(*row, chain.source_patch);
}

} // namespace

std::variant<const topology_record*, membership_cold_failure>
cold_record(const map_effective_view& view, record_ref reference, std::string_view type) noexcept {
    const auto found = view.record(reference);
    if (found.record != nullptr && record_type_name(found.record->value) == type)
        return found.record;
    const auto reason = record_refusal(reference, found, type);
    return membership_cold_failure{project_membership_refusal(reason), reason};
}

std::variant<lattice_cell, membership_cold_failure> cold_cell(const effective_surface& surface,
                                                              exact_xz point) noexcept {
    if (surface.pose)
        return posed;
    lattice_cell cell;
    if (cell_under(surface.ground.frame, point, cell) != exact_status::ok)
        return precision;
    return cell;
}

membership_vertex_result cold_vertex(const map_effective_view& view, const lattice_vertex& vertex) noexcept {
    const auto* surface = view.surface(vertex.surface_id);
    if (surface == nullptr) {
        space_refusal error{reference_missing};
        error.detail.surface_id(vertex.surface_id);
        return membership_cold_failure{missing_geometry, error};
    }
    if (surface->pose)
        return posed;
    exact_xz point;
    if (frame_world(surface->ground.frame, vertex.address, point) != exact_status::ok)
        return precision;
    return point;
}

membership_incidence cold_portal_incident(const fp::FpScope& fp, const map_effective_view& view,
                                          const cave_portal& portal, exact_xz point) noexcept {
    for (std::size_t i = 1; i < portal.interval.size(); ++i) {
        const auto a = cold_vertex(view, portal.interval[i - 1]);
        if (const auto* failure = std::get_if<membership_cold_failure>(&a))
            return *failure;
        const auto b = cold_vertex(view, portal.interval[i]);
        if (const auto* failure = std::get_if<membership_cold_failure>(&b))
            return *failure;
        if (on_segment(fp, point, *std::get_if<exact_xz>(&a), *std::get_if<exact_xz>(&b)))
            return true;
    }
    return false;
}

std::optional<membership_cold_failure> plan_cold_membership(const fp::FpScope& fp, const membership_cold_view& input,
                                                            exact_xz point,
                                                            std::span<const membership_bound_request> extra,
                                                            const membership_bound_context* shared,
                                                            membership_cold_plan& result) {
    const auto& view = input.indexed();
    result.candidates.clear();
    result.portals.clear();
    result.chains.clear();
    result.chain_cells.clear();
    result.demands.clear();
    result.incident.clear();
    result.validated.clear();
    if (std::ranges::any_of(extra, [&](const auto& demand) { return !demand.cell.valid_for(view); }))
        return membership_cold_failure{invalid, {}};
    // A shared context has checked its patches already.
    if (shared == nullptr)
        result.validated.resize(view.reads.size());
    for (const auto* row : input.footprints()) {
        const auto& footprint = std::get<space_footprint>(row->value);
        const auto cell = footprint_cell(view, footprint, point);
        const auto* present = std::get_if<std::optional<std::int32_t>>(&cell);
        if (present == nullptr) {
            if (std::holds_alternative<posed_geometry>(cell))
                return posed;
            if (std::holds_alternative<exact_status>(cell))
                return precision;
            const auto& detail = std::get<refusal>(cell);
            space_refusal cause{detail.reason};
            cause.detail = detail;
            return membership_cold_failure{missing_geometry, cause};
        }
        if (!*present)
            continue;
        const auto record = cold_record(view, footprint.space, "MapSpaceDoc");
        if (const auto* failure = std::get_if<membership_cold_failure>(&record))
            return *failure;
        const auto space = input.spaces().find(footprint.space.id);
        membership_cold_candidate candidate{row, space, {}};
        const std::array bounds{footprint.lower, footprint.upper};
        for (std::size_t side = 0; side < bounds.size(); ++side) {
            auto planned = plan_bound(view, *row, bounds[side], point, result.validated, shared);
            if (const auto* failure = std::get_if<membership_cold_failure>(&planned))
                return *failure;
            auto& placed = candidate.bounds[side];
            placed = std::get<membership_context_bound>(planned);
            if (placed.request && !placed.legacy)
                result.demands.push_back(*placed.request);
        }
        result.candidates.push_back(candidate);
    }
    for (const auto* row : input.portals()) {
        const auto& portal = std::get<cave_portal>(row->value);
        auto has = cold_portal_incident(fp, view, portal, point);
        if (const auto* failure = std::get_if<membership_cold_failure>(&has))
            return *failure;
        if (std::get<bool>(has))
            result.incident.push_back(row);
    }
    for (const auto* row : result.incident) {
        const auto& portal = std::get<cave_portal>(row->value);
        if (portal_uses_prism(portal, input.prisms()))
            continue;
        auto lower = demand_chain(fp, view, portal.band_bottom, point, result, shared);
        if (const auto* failure = std::get_if<membership_cold_failure>(&lower))
            return *failure;
        membership_cold_portal band{row, std::get<std::size_t>(lower), {}};
        if (portal.band_top) {
            auto upper = demand_chain(fp, view, *portal.band_top, point, result, shared);
            if (const auto* failure = std::get_if<membership_cold_failure>(&upper))
                return *failure;
            band.upper = std::get<std::size_t>(upper);
        }
        result.portals.push_back(band);
    }
    for (const auto& surface : view.surfaces) {
        if (!surface.indoor)
            continue;
        auto found_cell = cold_cell(surface, point);
        if (const auto* failure = std::get_if<membership_cold_failure>(&found_cell))
            return *failure;
        const auto cell = std::get<lattice_cell>(found_cell);
        const auto key = patch_for_cell(surface.ground.id, cell);
        const auto acquired = view.patch(key);
        if (acquired.payload == nullptr)
            continue;
        const auto& patch = acquired.payload->data();
        const auto slot = slot_cell(cell.x, cell.z);
        const auto local = patch_coordinates(patch, slot);
        if (!patch_has_cell(patch, local) ||
            (patch
                 .cells[static_cast<std::size_t>(local.z) * static_cast<std::size_t>(patch.rectangle.width) +
                        static_cast<std::size_t>(local.x)]
                 .flags &
             2U) == 0)
            continue;
        const auto read = static_cast<std::size_t>(view.read(key) - view.reads.data());
        result.demands.push_back({{read, slot}, {}});
    }
    result.demands.insert(result.demands.end(), extra.begin(), extra.end());
    return std::nullopt;
}

} // namespace khaoz::worlddata::map
