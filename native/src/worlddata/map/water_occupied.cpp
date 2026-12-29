#include "water_occupied.hpp"
#include "membership_work_limit.hpp"

#include "map_text.hpp"
#include "membership_prism.hpp"
#include "paint_clip.hpp"
#include "refusal_error.hpp"
#include "space_geometry.hpp"
#include "space_links.hpp"
#include "water_body.hpp"
#include "water_bound_chunks.hpp"
#include "water_bound_plan.hpp"
#include "water_diagnostics.hpp"
#include "water_occupied_rooms.hpp"

#include <algorithm>
#include <array>
#include <limits>
#include <map>
#include <memory_resource>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
using status = space_refinement_status;

struct planned_water_cell {
    cell_polygon polygon;
    water_bound_plan lower;
    std::optional<water_bound_plan> upper;
};

using footprint_outcome = std::variant<planned_water_cell, water_bound_gap>;

water_bound_gap refuse(status code, const refusal& detail, std::string message) {
    space_refusal error(detail.reason);
    error.detail = detail;
    return {code, std::move(error), std::move(message)};
}

water_bound_gap missing(reason code, std::string message, std::string_view path = {}) {
    auto failure = refuse(status::missing_geometry, refusal(code), std::move(message));
    if (!path.empty())
        failure.finding.detail.field_path(path);
    return failure;
}

water_bound_gap not_representable(std::string_view operation) {
    return refuse(status::not_representable, refusal(reason::geometry_not_representable).operation(operation),
                  "overflow");
}

std::string refinement_text(status code, std::string_view detail) {
    const auto prefix = code == status::capacity_exceeded   ? "capacity exceeded: "
                        : code == status::not_representable ? "not representable: "
                                                            : "missing geometry: ";
    return prefix + std::string(detail);
}

water_bound_gap partition_gap(water_bound_gap gap) {
    if (gap.finding.detail.budget().view() == "WaterDomainPairChecks")
        gap.status = status::capacity_exceeded;
    if (gap.status == status::invalid)
        gap.status = status::missing_geometry;
    gap.finding.refinement_status = gap.status;
    gap.detail = refinement_text(gap.status, gap.detail);
    return gap;
}

water_bound_gap bound_gap(water_bound_gap gap) {
    gap.detail = refinement_text(gap.status, gap.detail);
    return partition_gap(std::move(gap));
}

std::string cell_refusal_text(const space_refusal& finding) {
    const auto budget = finding.detail.budget().view();
    if (budget == "MaxSourceFacesPerBound")
        return "source faces";
    if (budget == "MaxPairChecks")
        return "pair checks";
    if (budget == "WaterDomainPairChecks")
        return "domain work exceeds " + std::to_string(finding.detail.limit()) + " pair checks";
    if (budget == "MaxRefinementFaces" || budget == "MaxRefinementVertices")
        return "refinement faces or vertices";
    if (finding.detail.reason == reason::bounds_invalid)
        return "cell";
    return finding.detail.operation().view() == "RefinePolygonWide" ? "overflow" : "degenerate triangle";
}

std::string partition_refusal_text(const refusal& failure) {
    const auto budget = failure.budget().view();
    if (budget == "MaxRefinementVertices" || budget == "MaxRefinementFaces")
        return "capacity exceeded: occupied pieces";
    if (budget == "MaxRecordDepth")
        return "capacity exceeded: prism depth";
    if (budget == "MaxInspectedFaces")
        return "capacity exceeded: prism vertices";
    if (failure.reason == reason::space_prism_parent_cycle)
        return "invalid prism parent cycle";
    if (failure.reason == reason::space_prism_separation_invalid)
        return "invalid prism separation";
    if (failure.reason == reason::space_prism_parent_mismatch)
        return "missing geometry: prism parent mismatch";
    if (failure.reason == reason::space_prism_parent_footprint_missing)
        return "missing geometry: prism parent footprint";
    if (failure.reason == reason::space_parent_cycle)
        return "invalid space parent cycle";
    if (failure.reason == reason::space_alias_cycle)
        return "invalid space alias cycle";
    if (failure.reason == reason::water_domain_empty || failure.reason == reason::water_domain_zero_area ||
        failure.reason == reason::water_domain_self_intersects || failure.reason == reason::bounds_invalid)
        return "water domain: " + water_domain_issue_text(failure) + ".";
    return failure.reason == reason::geometry_not_representable ? "overflow" : "occupied geometry";
}

bool window_holds(const map_effective_view& view, const membership_rect& area) {
    constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    if (view.status != space_acquire_status::complete || !view.witness.complete || view.scope.space_ids ||
        view.scope.min_y || view.scope.max_y)
        return false;
    for (const auto role : roles)
        if (std::ranges::find(view.scope.roles, role) == view.scope.roles.end())
            return false;
    membership_rect held;
    return scope_rectangle(view.scope, held) == exact_status::ok && held.contains(area.minimum) &&
           held.contains(area.maximum);
}

bool overlaps(const membership_rect& a, const membership_rect& b) {
    return a.minimum.x < b.maximum.x && b.minimum.x < a.maximum.x && a.minimum.z < b.maximum.z &&
           b.minimum.z < a.maximum.z;
}

std::vector<const topology_record*> records_of(const map_effective_view& view) {
    std::vector<const topology_record*> records;
    records.reserve(view.records.size());
    for (const auto& record : view.records) {
        const auto found = view.record(record.reference);
        if (found.record != nullptr)
            records.push_back(found.record);
    }
    return records;
}

void charge_footprint(const fp::FpScope& scope, const map_effective_view& view, const space_footprint& footprint,
                      const membership_rect& area, water_work_meter& meter) {
    meter.charge_footprint_cells(static_cast<std::int32_t>(footprint.slot_cells.size()));
    if (const auto* surface = view.surface(footprint.lattice.surface_id); surface != nullptr) {
        const auto pose = pose_for(surface->pose);
        const auto range = surface_cell_range(scope, surface->ground.frame, pose_ptr(pose), area.minimum, area.maximum);
        if (const auto* found = std::get_if<lattice_rect>(&range))
            meter.charge_bound_traversal(water_bound_candidates(*found));
        else if (const auto* refusal = std::get_if<khaoz::worlddata::map::refusal>(&range))
            reject(*refusal);
        else
            throw paint::precision_error{};
    }
}

footprint_outcome prepare_cell(const fp::FpScope& scope, const map_effective_view& view, water_bound_planner& planner,
                               const topology_record& row, std::int32_t slot, std::optional<cell_polygon>& predicted,
                               bool read_both = false) {
    const auto& footprint = std::get<space_footprint>(row.value);
    const auto* surface = view.surface(footprint.lattice.surface_id);
    if (surface == nullptr) {
        auto gap = missing(reason::reference_missing, "missing footprint lattice");
        gap.finding.detail.surface_id(footprint.lattice.surface_id)
            .patch(footprint.lattice)
            .record_id(row.id)
            .space_id(footprint.space.id);
        return gap;
    }
    const auto polygon = authored_cell(scope, *surface, footprint.lattice, slot);
    const auto* shape = std::get_if<cell_polygon>(&polygon);
    if (shape == nullptr)
        return not_representable("PrepareFootprints");
    predicted = *shape;
    const auto area = polygon_extent(*shape);
    auto lower = planner.plan(scope, {row.id, footprint, footprint.lower, area});
    std::optional<water_plan_result> upper;
    if (footprint.upper.kind != bound_kind::open_top && (read_both || std::holds_alternative<water_bound_plan>(lower)))
        upper.emplace(planner.plan(scope, {row.id, footprint, footprint.upper, area}));
    if (auto* gap = std::get_if<water_bound_gap>(&lower))
        return std::move(*gap);

    planned_water_cell result{*shape, std::move(std::get<water_bound_plan>(lower)), std::nullopt};
    if (upper) {
        if (auto* gap = std::get_if<water_bound_gap>(&*upper))
            return std::move(*gap);
        result.upper.emplace(std::move(std::get<water_bound_plan>(*upper)));
    }
    return result;
}

std::optional<water_bound_gap> add_canonical(water_occupied_collector& raw, water_occupied_storage& storage,
                                             const map_effective_view& view, const membership_bound_context& context,
                                             const topology_record& row, const planned_water_cell& plan,
                                             const space_refinement_limits& limits, water_pair_budget& pairs) {
    const auto& footprint = std::get<space_footprint>(row.value);
    const auto read = view.record(footprint.space);
    if (read.record == nullptr || !std::holds_alternative<space_record>(read.record->value)) {
        auto failure = record_refusal(footprint.space, read, "MapSpaceDoc");
        return water_bound_gap{status::missing_geometry, std::move(failure), "missing occupied space"};
    }

    auto lower = read_water_bound_plan(context, plan.lower);
    if (auto* gap = std::get_if<water_bound_gap>(&lower))
        return bound_gap(std::move(*gap));
    std::optional<water_bound_faces> upper;
    if (const auto& ceiling = plan.upper; ceiling) {
        auto faces = read_water_bound_plan(context, *ceiling);
        if (auto* gap = std::get_if<water_bound_gap>(&faces))
            return bound_gap(std::move(*gap));
        upper.emplace(std::move(std::get<water_bound_faces>(faces)));
    }
    const auto& bottom = std::get<water_bound_faces>(lower);
    std::array<wide_xz, 4> boundary;
    std::ranges::transform(plan.polygon, boundary.begin(), [](exact_xz point) { return wide_xz::from(point); });
    const auto roof = upper ? std::optional(std::span<const water_bound_face>(upper->faces)) : std::nullopt;
    water_exact_storage scratch(*std::pmr::new_delete_resource());
    auto geometry = refine_water_cell(scratch, {bottom.faces, roof, boundary}, limits, pairs);
    if (auto* error = std::get_if<water_refinement_failure>(&geometry)) {
        const auto& cause = error->reason();
        auto finding = cause ? *cause : space_refusal(reason::patch_unavailable);
        auto detail = cell_refusal_text(finding);
        if (error->status() == status::invalid && finding.detail.operation().view() == "RefinePolygonWide")
            detail = "degenerate triangle";
        return bound_gap({error->status(), std::move(finding), std::move(detail)});
    }
    auto& faces = std::get<water_refined_area>(geometry);
    const auto lower_complete = faces.lower_area == faces.cell_area;
    const auto upper_complete = !faces.upper_area || *faces.upper_area == faces.cell_area;
    if (!lower_complete || !upper_complete) {
        auto error = missing(reason::patch_unavailable, "missing geometry: canonical occupied bounds",
                             lower_complete ? "Upper" : "Lower");
        error.finding.detail.record_id(row.id).space_id(footprint.space.id).patch(footprint.lattice);
        return partition_gap(std::move(error));
    }

    const auto owner = water_space_owner(view, *read.record);
    const auto lo = water_occupied_boundary(storage, view, canonical_boundary_id(footprint.lower), "canonical-floor");
    const auto hi = water_occupied_boundary(storage, view, canonical_boundary_id(footprint.upper),
                                            upper ? "canonical-ceiling" : "open-top");
    for (auto& face : faces.faces) {
        const std::optional<water_part_height> ceiling =
            face.upper != nullptr ? std::optional<water_part_height>(face.upper->vertices) : std::nullopt;
        raw.append({owner, {lo, face.lower->vertices}, {hi, ceiling}, {}, {}, {}}, face.polygon);
    }
    return std::nullopt;
}

} // namespace

void water_occupied_storage::seal_digests() {
    const auto visit = [&](auto action) {
        for (auto& part : parts) {
            action(part.lower.identity);
            action(part.upper.identity);
        }
    };
    const auto row_for = [&](const membership_boundary_identity& identity) -> digest_row& {
        return digests->at({identity.owner, identity.role});
    };
    std::size_t bytes = 0;
    visit([&](const auto& identity) {
        auto& row = row_for(identity);
        if (row.offset == unstored_digest) {
            row.offset = bytes;
            bytes += row.text.size();
        }
    });
    digest_text_.resize(bytes);
    for (const auto& [id, row] : *digests)
        if (row.offset != unstored_digest)
            std::ranges::copy(row.text, digest_text_.data() + row.offset);
    visit([&](auto& identity) {
        const auto& row = row_for(identity);
        identity.digest = {digest_text_.data() + row.offset, row.text.size()};
    });
    digests.reset();
}

static water_occupied_result prepare(const fp::FpScope& scope, const map_effective_view& view,
                                     const water_occupied_input& input, const space_refinement_limits& limits,
                                     water_work_meter& meter) {
    if (view.status == space_acquire_status::capacity_exceeded)
        return refuse(status::capacity_exceeded, refusal(reason::work_capacity_exceeded),
                      "occupied water acquisition capacity exceeded");
    if (view.status == space_acquire_status::not_representable)
        return not_representable("OccupiedWaterAcquisition");

    const auto records = records_of(view);
    std::vector<const topology_record*> footprints, prisms;
    for (const auto* record : records) {
        if (std::holds_alternative<space_footprint>(record->value))
            footprints.push_back(record);
        if (std::holds_alternative<prism_domain>(record->value))
            prisms.push_back(record);
    }
    if (const auto& declared = input.declared; declared) {
        for (const auto* row : *declared)
            charge_footprint(scope, view, *row, input.area, meter);
    } else {
        for (const auto* row : footprints)
            charge_footprint(scope, view, std::get<space_footprint>(row->value), input.area, meter);
    }
    if (!view.witness.complete) {
        auto gap = missing(reason::acquisition_incomplete, "missing geometry: occupied water acquisition", "Witness");
        if (!view.unavailable.empty()) {
            const auto& first = view.unavailable.front();
            gap.finding.detail.patch(first.key).subject_kind(first.what);
            gap.finding.patch_status = first.status;
            gap.detail = "missing geometry: " + std::string(first.what) + " " + water_patch_name(first.key) + " (" +
                         std::string(water_patch_status(first.status)) + ")";
        }
        return gap;
    }
    if (!window_holds(view, input.area))
        return missing(reason::acquisition_incomplete,
                       "missing geometry: occupied water window is not proven complete in this view", "Scope");
    if (prisms.size() > static_cast<std::size_t>(max_membership_rooms))
        return refuse(status::capacity_exceeded,
                      refusal(reason::work_capacity_exceeded)
                          .budget(membership_rooms_budget)
                          .actual_count(static_cast<std::int64_t>(prisms.size()))
                          .limit(max_membership_rooms),
                      "prism records or vertices");
    std::size_t vertices = 0;
    for (const auto* row : prisms)
        vertices += prism_vertex_count(std::get<prism_domain>(row->value).footprint);
    if (vertices > static_cast<std::size_t>(limits.vertices))
        return refuse(status::capacity_exceeded,
                      refusal(reason::work_capacity_exceeded)
                          .budget("MaxRefinementVertices")
                          .actual_count(static_cast<std::int64_t>(vertices))
                          .limit(limits.vertices),
                      "capacity exceeded: capacity exceeded: prism records or vertices");

    water_bound_planner planner(view, limits, &meter);
    auto ordered = footprints;
    std::ranges::sort(ordered, [](const auto* a, const auto* b) { return ordinal_compare(a->id, b->id) < 0; });
    std::vector<membership_bound_request> demands;
    std::optional<water_bound_gap> patch_capacity;
    for (const auto* record : ordered) {
        const auto& footprint = std::get<space_footprint>(record->value);
        for (const auto slot : footprint.slot_cells) {
            std::optional<cell_polygon> predicted;
            auto plan = prepare_cell(scope, view, planner, *record, slot, predicted);
            const bool inside = !predicted || overlaps(polygon_extent(*predicted), input.area);
            if (const auto* found = std::get_if<planned_water_cell>(&plan)) {
                if (inside && !patch_capacity) {
                    demands.insert(demands.end(), found->lower.cells.begin(), found->lower.cells.end());
                    if (const auto& upper = found->upper; upper)
                        demands.insert(demands.end(), upper->cells.begin(), upper->cells.end());
                }
            } else {
                const auto& gap = std::get<water_bound_gap>(plan);
                if (!patch_capacity && gap.finding.detail.budget().view() == "MaxContextPatches")
                    patch_capacity = gap;
            }
        }
    }
    auto context = membership_bound_context::prepare(
        view, demands,
        {static_cast<std::size_t>(limits.context_patches), static_cast<std::size_t>(limits.context_faces), nullptr,
         false, scene_bound_preparation(meter.scene())},
        std::move(planner).take_validation(), membership_opening_mode::exact_triangles);
    if (const auto* error = std::get_if<membership_cold_failure>(&context)) {
        require_memory(error->reason());
        if (const auto& detail = error->reason(); detail)
            return bound_gap({status::capacity_exceeded, *detail, "context faces"});
        return not_representable("PrepareFootprints");
    }
    if (patch_capacity)
        return bound_gap(std::move(*patch_capacity));

    auto storage =
        std::make_unique<water_occupied_storage>(*std::pmr::new_delete_resource(), input.limbs, meter.scene());
    std::size_t clip_checks = 0;
    prism_coverage::occupied_clip_work clips(clip_checks);
    water_occupied_collector raw(storage->exact(), limits, storage->workspace(), &clips);
    water_pair_budget pairs(limits.pair_checks, water_budget_mode::validation, &meter.pairs());
    const auto& held = std::get<membership_bound_context>(context);
    water_bound_planner planned(held, limits, meter);
    for (const auto* record : footprints) {
        const auto& footprint = std::get<space_footprint>(record->value);
        const auto owner = view.record(footprint.space);
        if (owner.record == nullptr || !std::holds_alternative<space_record>(owner.record->value)) {
            auto error = record_refusal(footprint.space, owner, "MapSpaceDoc");
            const auto detail = "missing geometry: record '" + std::string(footprint.space.id) + "' " +
                                water_patch_name(footprint.space.anchor) + " (" +
                                std::string(water_patch_status(owner.status)) + ")";
            return partition_gap({status::missing_geometry, std::move(error), detail});
        }
        const auto* surface = view.surface(footprint.lattice.surface_id);
        if (surface == nullptr)
            return partition_gap(refuse(
                status::missing_geometry, refusal(reason::reference_missing).surface_id(footprint.lattice.surface_id),
                "missing geometry: surface '" + std::string(footprint.lattice.surface_id) + "'"));
        for (const auto slot : footprint.slot_cells) {
            const auto authored = authored_cell(scope, *surface, footprint.lattice, slot);
            const auto* shape = std::get_if<cell_polygon>(&authored);
            if (shape == nullptr)
                return not_representable("BuildWide");
            if (!overlaps(polygon_extent(*shape), input.area))
                continue;
            std::optional<cell_polygon> predicted;
            // The prepared read charges both bounds before reporting the first bound refusal.
            auto outcome = prepare_cell(scope, view, planned, *record, slot, predicted, true);
            if (auto* gap = std::get_if<water_bound_gap>(&outcome))
                return bound_gap(std::move(*gap));
            if (auto error = add_canonical(raw, *storage, view, held, *record, std::get<planned_water_cell>(outcome),
                                           limits, pairs))
                return std::move(*error);
        }
    }
    prepare_water_rooms(scope, view, *storage, raw, prisms, pairs);
    storage->parts = finish_water_partitions(view, *storage, raw, limits, input.area, pairs);
    storage->seal_digests();
    return std::unique_ptr<const water_occupied_storage>(std::move(storage));
}

water_occupied_result prepare_water_occupied(const fp::FpScope& scope, const map_effective_view& view,
                                             const water_occupied_input& input, const space_refinement_limits& limits,
                                             water_work_meter& meter) {
    try {
        return prepare(scope, view, input, limits, meter);
    } catch (const refusal_error& failure) {
        if (failure.detail.reason == reason::out_of_memory)
            throw std::bad_alloc{};
        if (meter.scene() && failure.detail.reason == reason::work_capacity_exceeded &&
            (failure.detail.budget().view() == "MaxPreparedFaces" ||
             failure.detail.budget().view() == "MaxPreparedBytes"))
            throw;
        if (failure.detail.budget().view() == prism_coverage::occupied_clip_budget) {
            const auto text = "capacity exceeded: MaxOccupiedClipWork (" +
                              std::to_string(failure.detail.actual_count()) + " > " +
                              std::to_string(failure.detail.limit()) + ")";
            return refuse(status::capacity_exceeded, failure.detail, text);
        }
        const auto code = failure.detail.reason == reason::work_capacity_exceeded       ? status::capacity_exceeded
                          : failure.detail.reason == reason::geometry_not_representable ? status::not_representable
                                                                                        : status::missing_geometry;
        return partition_gap(refuse(code, failure.detail, partition_refusal_text(failure.detail)));
    } catch (const water_work_refusal& failure) {
        if (failure.finding.budget().view() != "WaterDomainPairChecks")
            throw;
        const auto text = "domain work exceeds " + std::to_string(failure.finding.limit()) + " pair checks";
        return partition_gap(refuse(status::capacity_exceeded, failure.finding, text));
    } catch (const paint::precision_error&) {
        return partition_gap(not_representable("BuildWide"));
    }
}

} // namespace khaoz::worlddata::map
