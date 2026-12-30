#include "water_bound_plan.hpp"

#include "water_bound_chunks.hpp"
#include "water_diagnostics.hpp"
#include "water_opening.hpp"

#include <algorithm>
#include <cstdint>
#include <limits>
#include <string>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
using status = space_refinement_status;

bool equals(const bound_ref& a, const bound_ref& b) {
    if (a.kind != b.kind || a.surface_id != b.surface_id)
        return false;
    if (const auto& first = a.opening; first) {
        const auto& second = b.opening;
        return second && first->id == second->id && first->anchor == second->anchor;
    }
    return !b.opening;
}

space_refusal finding(const water_bound_request& input, reason code) {
    space_refusal result(code);
    result.detail.record_id(input.footprint_id).space_id(input.footprint.space.id).patch(input.footprint.lattice);
    if (const auto& surface = input.bound.surface_id; surface)
        result.detail.surface_id(*surface);
    return result;
}

water_bound_gap source_limit(const water_bound_request& input, std::optional<std::int64_t> count, std::int32_t limit,
                             std::string detail) {
    auto error = finding(input, reason::work_capacity_exceeded);
    error.detail.budget("MaxSourceFacesPerBound").limit(limit);
    if (count)
        error.detail.actual_count(*count);
    return {status::capacity_exceeded, std::move(error), std::move(detail)};
}

water_bound_gap bad_patch(const water_bound_request& input, patch_key_view patch, std::int32_t slot,
                          space_lookup_patch observed) {
    auto error = finding(input, reason::patch_unavailable);
    error.detail.patch(patch).slot_cell(slot);
    error.patch_status = observed.status;
    std::string detail = "patch " + water_patch_name(patch) + ": " + std::string(water_patch_status(observed.status));
    if (observed.status == surface_patch_status::present)
        detail += " without payload";
    return {status::missing_geometry, std::move(error), std::move(detail)};
}

std::string lower_detail(const space_refusal& problem, const space_footprint& footprint, patch_key_view key,
                         bool invalid) {
    const auto& detail = problem.detail;
    if (!invalid) {
        if (problem.related_record_id)
            return "space '" + std::string(footprint.space.id) + "' " + water_patch_name(footprint.space.anchor) +
                   ": " +
                   std::string(water_patch_status(problem.patch_status.value_or(surface_patch_status::unloaded)));
        const auto patch = water_patch_name(key);
        if (detail.reason == reason::reference_missing)
            return "surface '" + std::string(footprint.lower.surface_id.value_or("")) + "' " + patch + ": missing";
        const auto observed = problem.patch_status.value_or(surface_patch_status::unloaded);
        return "patch " + patch + ": " + std::string(water_patch_status(observed)) +
               (observed == surface_patch_status::present ? " without payload" : "");
    }
    const auto field = detail.field_path().view();
    if (field == "Space.Kind")
        return "legacy recipe: space";
    if (field == "Upper.Kind")
        return "legacy recipe: upper";
    if (field == "Lattice.SurfaceId")
        return "legacy recipe: lattice";
    return field.starts_with("Lower.Surface") ? "legacy recipe: surface" : "legacy recipe: height";
}

water_bound_gap precision(const water_bound_request& input) {
    auto error = finding(input, reason::geometry_not_representable);
    error.detail.operation("BoundFaces");
    return {status::not_representable, std::move(error), "overflow"};
}

water_bound_gap context_gap(const membership_cold_failure& failure, const water_bound_request& request) {
    if (const auto& error = failure.reason(); error) {
        require_memory(error);
        if (failure.status() == membership_status::capacity_exceeded)
            return {status::capacity_exceeded, *error, "context patches"};
        if (failure.status() == membership_status::missing_geometry)
            return {status::missing_geometry, *error, "missing bound geometry"};
        if (failure.status() == membership_status::invalid)
            return {status::invalid, *error, "invalid bound geometry"};
    }
    return precision(request);
}

std::optional<std::int64_t> count_of(uint128 count) {
    const auto signed_max = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());
    if (count <= uint128::from(signed_max))
        return static_cast<std::int64_t>(count.low);
    return std::nullopt;
}

} // namespace

water_bound_planner::water_bound_planner(const map_effective_view& view, const space_refinement_limits& limits,
                                         water_work_meter* meter)
    : view_(view), limits_(limits), meter_(meter) {
    validation_.grow(view.reads.size());
}

water_bound_planner::water_bound_planner(const membership_bound_context& prepared,
                                         const space_refinement_limits& limits, water_work_meter& meter)
    : view_(prepared.view()), limits_(limits), meter_(&meter), prepared_(&prepared) {}

std::variant<std::size_t, membership_cold_failure> water_bound_planner::validated_patch(patch_key_view key) {
    if (prepared_ == nullptr)
        return validate_membership_patch(view_, key, validation_, limits_.context_patches, "Bound");

    const auto* read = view_.read(key);
    if (read != nullptr) {
        const auto index = static_cast<std::size_t>(read - view_.reads.data());
        if (prepared_->validated(index) != nullptr)
            return index;
    }
    space_refusal failure(refusal_reason::context_demand_unprepared);
    failure.detail.patch(key).operation("ValidatedPatch");
    return membership_cold_failure{membership_status::context_unprepared, std::move(failure)};
}

void water_bound_planner::charge_faces(std::int64_t faces, bool lower) {
    if (meter_ == nullptr)
        return;
    meter_->charge_read(faces);
    if (lower)
        meter_->count_lower_faces(static_cast<std::int32_t>(faces));
    else
        meter_->count_upper_faces(static_cast<std::int32_t>(faces));
}

water_plan_result water_bound_planner::plan(const fp::FpScope& scope, const water_bound_request& input) {
    const auto& area = input.area;
    if (area.minimum.x >= area.maximum.x || area.minimum.z >= area.maximum.z) {
        auto error = finding(input, reason::bounds_invalid);
        error.detail.field_path(area.minimum.x >= area.maximum.x ? "Bounds.X" : "Bounds.Z");
        return water_bound_gap{status::invalid, std::move(error), "cell"};
    }
    const auto lower = equals(input.footprint.lower, input.bound);
    if (!lower && input.bound.kind == bound_kind::legacy_exterior_v1) {
        auto error = finding(input, reason::legacy_exterior_open_top_required);
        error.detail.field_path("Upper.Kind");
        return water_bound_gap{status::invalid, std::move(error), "legacy recipe: upper"};
    }
    if (input.bound.kind == bound_kind::horizontal_opening)
        return opening(scope, input, lower);
    return physical(scope, input, lower);
}

water_plan_result water_bound_planner::physical(const fp::FpScope& scope, const water_bound_request& input,
                                                bool lower) {
    const auto* surface = input.bound.surface_id ? view_.surface(*input.bound.surface_id) : nullptr;
    if (surface == nullptr) {
        if (lower && input.bound.kind == bound_kind::legacy_exterior_v1) {
            const auto cell = classify_lower_cell(view_, input.footprint_id, input.footprint, {0, 0});
            if (const auto& error = cell.failure; error)
                return water_bound_gap{status::invalid, *error,
                                       lower_detail(*error, input.footprint, cell.patch, true)};
        }
        auto error = finding(input, reason::reference_missing);
        error.detail.field_path(lower ? "Lower.SurfaceId" : "Upper.SurfaceId");
        return water_bound_gap{status::missing_geometry, std::move(error),
                               "surface '" + std::string(input.bound.surface_id.value_or("")) + "': missing"};
    }
    const auto& area = input.area;
    const auto pose = pose_for(surface->pose);
    const auto calculated =
        surface_cell_range(scope, surface->ground.frame, pose_ptr(pose), area.minimum, area.maximum);
    const auto* range = std::get_if<lattice_rect>(&calculated);
    if (range == nullptr)
        return precision(input);
    const auto traversal = water_bound_candidates(*range);
    if (meter_ != nullptr)
        meter_->charge_bound_traversal(traversal);
    if (traversal.cells > uint128::from(static_cast<std::uint64_t>(limits_.source_faces_per_bound)))
        return source_limit(input, count_of(traversal.cells), limits_.source_faces_per_bound,
                            "source faces: cell range");

    water_bound_plan result;
    std::int64_t count = 0;
    for (auto z = range->min_z; z < range->max_z; ++z) {
        for (auto x = range->min_x; x < range->max_x; ++x) {
            const patch_key_view key{surface->ground.id, floor_slot(x), floor_slot(z)};
            const auto slot = slot_cell(x, z);
            if (lower) {
                const auto classified = classify_lower_cell(view_, input.footprint_id, input.footprint, {x, z});
                if (const auto& failure = classified.failure; failure) {
                    const auto invalid = classified.kind == lower_cell_kind::invalid_recipe;
                    return water_bound_gap{invalid ? status::invalid : status::missing_geometry, *failure,
                                           lower_detail(*failure, input.footprint, classified.patch, invalid)};
                }
                if (const auto& tag = classified.tag; tag)
                    result.compatibility.push_back(*tag);
                if (classified.kind != lower_cell_kind::physical)
                    continue;
            }
            const auto observed = view_.patch(key);
            if (observed.status == surface_patch_status::known_empty)
                continue;
            if (observed.status != surface_patch_status::present || observed.payload == nullptr)
                return bad_patch(input, key, slot, observed);

            if (meter_ == nullptr) {
                const auto checked = validated_patch(key);
                if (const auto* failure = std::get_if<membership_cold_failure>(&checked))
                    return context_gap(*failure, input);
            }
            const auto faces = count_acquired_cell_faces(surface->ground, observed.payload->data(), slot);
            const auto* measured = std::get_if<std::int64_t>(&faces);
            if (measured == nullptr) {
                const auto& refusal = std::get<khaoz::worlddata::map::refusal>(faces);
                space_refusal error(refusal.reason);
                error.detail = refusal;
                return water_bound_gap{status::invalid, std::move(error), "invalid source patch"};
            }
            charge_faces(*measured, lower);
            const auto index = validated_patch(key);
            if (const auto* failure = std::get_if<membership_cold_failure>(&index))
                return context_gap(*failure, input);
            count += *measured;
            if (count > limits_.source_faces_per_bound) {
                auto failure = source_limit(input, count, limits_.source_faces_per_bound, "source faces");
                failure.finding.detail.patch(key).slot_cell(slot);
                return failure;
            }
            if (*measured != 0)
                result.cells.push_back({{std::get<std::size_t>(index), slot}, std::nullopt});
        }
    }
    return result;
}

water_plan_result water_bound_planner::opening(const fp::FpScope& scope, const water_bound_request& input, bool lower) {
    const auto& reference = input.bound.opening;
    if (!reference) {
        auto error = finding(input, reason::schema_value_required);
        error.detail.field_path(lower ? "Lower.Opening" : "Upper.Opening");
        return water_bound_gap{status::missing_geometry, std::move(error), "opening: missing reference"};
    }
    const auto read = view_.record(*reference);
    const auto* opening = read.record == nullptr ? nullptr : std::get_if<horizontal_opening>(&read.record->value);
    if (opening == nullptr) {
        auto error =
            finding(input, read.record == nullptr ? reason::patch_unavailable : reason::reference_kind_mismatch);
        error.detail.patch(reference->anchor).related_record_id(reference->id);
        error.patch_status = read.status;
        error.expected_record_type = "MapHorizontalOpening";
        if (read.record != nullptr)
            error.detail.record_type(record_type_name(read.record->value));
        return water_bound_gap{status::missing_geometry, std::move(error), "missing opening"};
    }
    const auto* surface = view_.surface(opening->patch.surface_id);
    if (surface == nullptr) {
        auto error = finding(input, reason::reference_missing);
        error.detail.related_record_id(reference->id).surface_id(opening->patch.surface_id).patch(opening->patch);
        return water_bound_gap{status::missing_geometry, std::move(error), "opening: missing surface"};
    }
    const auto& area = input.area;
    const auto pose = pose_for(surface->pose);
    const auto calculated =
        surface_cell_range(scope, surface->ground.frame, pose_ptr(pose), area.minimum, area.maximum);
    const auto* range = std::get_if<lattice_rect>(&calculated);
    if (range == nullptr)
        return precision(input);
    const auto traversal = water_bound_candidates(*range);
    if (meter_ != nullptr)
        meter_->charge_bound_traversal(traversal);
    if (traversal.cells > uint128::from(static_cast<std::uint64_t>(limits_.source_faces_per_bound))) {
        auto failure =
            source_limit(input, count_of(traversal.cells), limits_.source_faces_per_bound, "source faces: cell range");
        failure.finding.detail.related_record_id(reference->id).surface_id(surface->ground.id).patch(opening->patch);
        return failure;
    }
    const auto index = validated_patch(opening->patch);
    if (const auto* failure = std::get_if<membership_cold_failure>(&index))
        return context_gap(*failure, input);

    const auto read_index = std::get<std::size_t>(index);
    const auto* validated = prepared_ == nullptr ? validation_.find(read_index) : prepared_->validated(read_index);
    const auto& patch = validated->patch();
    water_bound_plan planned;
    std::vector<std::int32_t> slots(opening->slot_cells.begin(), opening->slot_cells.end());
    std::ranges::sort(slots);
    std::int64_t count = 0;
    for (const auto slot : slots) {
        const auto points = authored_cell(scope, *surface, opening->patch, slot);
        const auto* polygon = std::get_if<cell_polygon>(&points);
        if (polygon == nullptr)
            return precision(input);
        const auto box = polygon_extent(*polygon);
        if (box.minimum.x >= area.maximum.x || box.maximum.x <= area.minimum.x || box.minimum.z >= area.maximum.z ||
            box.maximum.z <= area.minimum.z)
            continue;
        const auto faces = count_opening_surface_faces(patch, slot);
        const auto* measured = std::get_if<std::size_t>(&faces);
        if (measured == nullptr)
            return context_gap(std::get<membership_cold_failure>(faces), input);
        charge_faces(static_cast<std::int64_t>(*measured), lower);
        count += static_cast<std::int64_t>(*measured);
        if (count > limits_.source_faces_per_bound) {
            auto failure = source_limit(input, count, limits_.source_faces_per_bound, "source faces");
            failure.finding.detail.related_record_id(reference->id)
                .surface_id(surface->ground.id)
                .patch(opening->patch)
                .slot_cell(slot);
            return failure;
        }
        planned.cells.push_back({{read_index, slot}, reference});
    }
    return planned;
}

} // namespace khaoz::worlddata::map
