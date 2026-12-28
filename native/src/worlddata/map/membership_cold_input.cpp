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

bound_result plan_bound(const fp::FpScope& fp, const map_effective_view& view, const topology_record& row,
                        const bound_ref& bound, exact_xz point, membership_patch_validation& validated,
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
    const auto found_cell = cold_geometry(cells_at(fp, *surface, point));
    if (const auto* failure = std::get_if<membership_cold_failure>(&found_cell))
        return *failure;
    const auto candidates = std::get<surface_cells>(found_cell).data();
    if (candidates.empty())
        return membership_cold_failure{missing_geometry, {}};
    const auto cell = candidates.front();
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
        auto checked =
            validate_membership_patch(view, key, validated, point_context_patches(view.scope.limits), "ValidatedPatch");
        if (const auto* failure = std::get_if<membership_cold_failure>(&checked))
            return *failure;
    } else if (shared->validated(read) == nullptr) {
        return unprepared_patch(view, read, "ValidatedPatch");
    }
    if (opening != nullptr) {
        if (opening->patch != key || std::ranges::find(opening->slot_cells, slot) == opening->slot_cells.end()) {
            auto error = bound_cell_refusal(row, key, slot, space_opening_ownership_invalid);
            error.related_record_id = filled(bound.opening).id;
            return membership_cold_failure{missing_geometry, error};
        }
        const auto absent = find_opening_cell(patch, slot);
        if (const auto* failure = std::get_if<membership_cold_failure>(&absent))
            return *failure;
    } else if (!patch_present(patch, local)) {
        return membership_cold_failure{missing_geometry, bound_cell_refusal(row, key, slot)};
    }
    return membership_context_bound{membership_bound_request{{read, slot}, bound.opening}, legacy};
}

/// Validates the patch behind a source chain. One past the allowance refuses only when the context is prepared, so
/// every rule of the later bands still comes first.
std::optional<membership_cold_failure> admit_source(const map_effective_view& view, std::string_view chain,
                                                    patch_key_view key, membership_cold_plan& out,
                                                    const membership_bound_context* shared) {
    if (view.surface(key.surface_id) == nullptr) {
        space_refusal error{reference_missing};
        error.detail.surface_id(key.surface_id);
        return membership_cold_failure{missing_geometry, error};
    }
    const auto acquired = view.patch(key);
    if (acquired.status != surface_patch_status::present || acquired.payload == nullptr) {
        space_refusal error{patch_unavailable};
        error.detail.record_id(chain).patch(key);
        error.patch_status = acquired.status;
        return membership_cold_failure{missing_geometry, error};
    }
    if (shared != nullptr) {
        const auto read = static_cast<std::size_t>(view.read(key) - view.reads.data());
        return shared->validated(read) != nullptr ? std::nullopt
                                                  : std::optional{unprepared_patch(view, read, "ValidatedPatch")};
    }
    const auto limit = point_context_patches(view.scope.limits);
    auto checked = validate_membership_patch(view, key, out.validated, limit, "ValidatedPatch");
    const auto* failure = std::get_if<membership_cold_failure>(&checked);
    if (failure == nullptr)
        return std::nullopt;
    if (failure->status() != capacity_exceeded || failure->out_of_memory() || out.validated.count() < limit)
        return *failure;
    if (!out.pending)
        out.pending = *failure;
    return out.pending->out_of_memory() ? out.pending : std::nullopt;
}

using chain_result = std::variant<std::size_t, membership_cold_failure>;

chain_result demand_chain(const fp::FpScope& fp, const map_effective_view& view, record_ref ref, exact_xz point,
                          membership_cold_plan& out, const membership_bound_context* shared) {
    const auto found = cold_record(view, ref, "MapBoundaryChain");
    if (const auto* failure = std::get_if<membership_cold_failure>(&found))
        return *failure;
    const auto* row = std::get<const topology_record*>(found);
    const auto& chain = std::get<boundary_chain>(row->value);
    for (std::size_t i = 1; i < chain.vertices.size(); ++i) {
        const auto first = cold_vertex(fp, view, chain.vertices[i - 1].vertex);
        if (const auto* failure = std::get_if<membership_cold_failure>(&first))
            return *failure;
        const auto second = cold_vertex(fp, view, chain.vertices[i].vertex);
        if (const auto* failure = std::get_if<membership_cold_failure>(&second))
            return *failure;
        const auto end = std::get<exact_xz>(second);
        if (!on_segment(fp, point, std::get<exact_xz>(first), end) || (end == point && i + 1 < chain.vertices.size()))
            continue;
        const auto segment = chain.vertices.subspan(i - 1, 2);
        membership_cold_chain prepared{ref, row, segment, out.chain_cells.size(), 0};
        if (chain.source_patch)
            if (auto failure = admit_source(view, row->id, *chain.source_patch, out, shared))
                return *std::move(failure);
        const auto demand_result = membership_chain_cells(view, chain, segment);
        if (std::holds_alternative<membership_prepare_failure>(demand_result))
            return precision;
        const auto& demand = std::get<membership_chain_demand>(demand_result);
        if (demand.read) {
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

/// The chain of the band at one rank. A band that came before keeps the chain of its first arrival.
chain_result demand_band(const fp::FpScope& fp, const map_effective_view& view, std::size_t rank, exact_xz point,
                         membership_cold_plan& out, const membership_bound_context* shared) {
    auto& chain = out.band_chains[rank];
    if (!out.bands.fresh(rank)) {
        chain = out.band_chains[out.bands.first(rank)];
        return chain;
    }
    auto made = demand_chain(fp, view, out.band_references[rank], point, out, shared);
    if (const auto* index = std::get_if<std::size_t>(&made))
        chain = *index;
    return made;
}

} // namespace

std::size_t point_context_patches(const space_query_limits& limits) noexcept {
    return static_cast<std::size_t>(limits.refinement
                                        ? std::min(limits.candidate_patches, limits.refinement->context_patches)
                                        : limits.candidate_patches);
}

std::variant<const topology_record*, membership_cold_failure>
cold_record(const map_effective_view& view, record_ref reference, std::string_view type) noexcept {
    const auto found = view.record(reference);
    if (found.record != nullptr && record_type_name(found.record->value) == type)
        return found.record;
    const auto reason = record_refusal(reference, found, type);
    return membership_cold_failure{project_membership_refusal(reason), reason};
}

membership_vertex_result cold_vertex(const fp::FpScope& fp, const map_effective_view& view,
                                     const lattice_vertex& vertex) noexcept {
    const auto* surface = view.surface(vertex.surface_id);
    if (surface == nullptr) {
        space_refusal error{reference_missing};
        error.detail.surface_id(vertex.surface_id);
        return membership_cold_failure{missing_geometry, error};
    }
    const auto pose = pose_for(surface->pose);
    return cold_geometry(surface_vertex(fp, surface->ground.frame, pose_ptr(pose), vertex.address));
}

membership_incidence cold_portal_incident(const fp::FpScope& fp, const map_effective_view& view,
                                          const cave_portal& portal, exact_xz point, std::size_t* segments) noexcept {
    for (std::size_t i = 1; i < portal.interval.size(); ++i) {
        if (segments != nullptr)
            ++*segments;
        const auto a = cold_vertex(fp, view, portal.interval[i - 1]);
        if (const auto* failure = std::get_if<membership_cold_failure>(&a))
            return *failure;
        const auto b = cold_vertex(fp, view, portal.interval[i]);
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
    result.band_references.clear();
    result.pending.reset();
    // A shared context has checked its patches already.
    result.validated.reset(shared == nullptr ? view.reads.size() : 0);
    if (std::ranges::any_of(extra, [&](const auto& demand) { return !demand.cell.valid_for(view); }))
        return membership_cold_failure{invalid, {}};
    for (const auto* row : input.footprints()) {
        const auto& footprint = std::get<space_footprint>(row->value);
        const auto cell = cold_geometry(footprint_cell(fp, view, footprint, point));
        if (const auto* failure = std::get_if<membership_cold_failure>(&cell))
            return *failure;
        const auto* present = std::get_if<std::optional<std::int32_t>>(&cell);
        if (!*present)
            continue;
        const auto record = cold_record(view, footprint.space, "MapSpaceDoc");
        if (const auto* failure = std::get_if<membership_cold_failure>(&record))
            return *failure;
        const auto space = input.spaces().find(footprint.space.id);
        membership_cold_candidate candidate{row, space, {}};
        const std::array bounds{footprint.lower, footprint.upper};
        for (std::size_t side = 0; side < bounds.size(); ++side) {
            auto planned = plan_bound(fp, view, *row, bounds[side], point, result.validated, shared);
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
    std::erase_if(result.incident,
                  [&](const auto* row) { return input.portal_uses_prism(std::get<cave_portal>(row->value)); });
    auto& references = result.band_references;
    for (const auto* row : result.incident) {
        const auto& portal = std::get<cave_portal>(row->value);
        references.push_back(portal.band_bottom);
        if (portal.band_top)
            references.push_back(*portal.band_top);
    }
    result.bands.build(references.size(),
                       [&](std::size_t a, std::size_t b) { return compare_record_ref(references[a], references[b]); });
    result.band_chains.resize(references.size());
    std::size_t rank = 0;
    for (const auto* row : result.incident) {
        const auto& portal = std::get<cave_portal>(row->value);
        auto lower = demand_band(fp, view, rank++, point, result, shared);
        if (const auto* failure = std::get_if<membership_cold_failure>(&lower))
            return *failure;
        membership_cold_portal band{row, std::get<std::size_t>(lower), {}};
        if (portal.band_top) {
            auto upper = demand_band(fp, view, rank++, point, result, shared);
            if (const auto* failure = std::get_if<membership_cold_failure>(&upper))
                return *failure;
            band.upper = std::get<std::size_t>(upper);
        }
        result.portals.push_back(band);
    }
    for (const auto& surface : view.surfaces) {
        if (!surface.indoor)
            continue;
        const auto found = cold_geometry(cells_at(fp, surface, point, &view));
        if (const auto* failure = std::get_if<membership_cold_failure>(&found))
            return *failure;
        for (const auto cell : std::get<surface_cells>(found).data()) {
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
    }
    result.demands.insert(result.demands.end(), extra.begin(), extra.end());
    return std::nullopt;
}

} // namespace khaoz::worlddata::map
