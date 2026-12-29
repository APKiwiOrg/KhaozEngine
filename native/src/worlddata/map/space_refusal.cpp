#include "space_refusal.hpp"

#include "membership_work_limit.hpp"

namespace khaoz::worlddata::map {
namespace {

using enum refusal_reason;

bool has_resolution(const space_refusal& error, std::uint8_t status) noexcept {
    return error.detail.has(refusal_field::resolution_status) && error.detail.resolution_status() == status;
}

bool geometry_capacity(const space_refusal& error) noexcept {
    if (error.refinement_status == space_refinement_status::capacity_exceeded)
        return true;
    if (error.detail.reason != work_capacity_exceeded)
        return false;
    const auto budget = error.detail.budget().view();
    return budget == "WaterDomainPairChecks" ||
           (!error.refinement_status &&
            (budget == membership_rooms_budget || budget == "MaxRecordReads" || budget == "MaxRecordDepth" ||
             budget == "MaxInspectedFaces" || budget == "MaxRefinementFaces" || budget == "MaxRefinementVertices"));
}

bool geometry_precision_failure(const space_refusal& error) noexcept {
    const auto reason = error.detail.reason;
    if (error.refinement_status == space_refinement_status::not_representable ||
        (error.detail.operation().view() == "Freeze" && (reason == value_nonfinite || reason == value_outside_range)))
        return true;
    if (!error.refinement_status && (error.arithmetic_cause || reason == geometry_not_representable))
        return true;
    const auto operation = error.detail.operation().view();
    return reason == geometry_not_representable && operation != "RefinePolygonWide" && operation != "Normal" &&
           operation != "paint intersection";
}

} // namespace

bool geometry_invalid(const space_refusal& error) noexcept {
    if (has_resolution(error, invalid_resolution))
        return true;
    switch (error.detail.reason) {
    case geometry_vertex_sequence_invalid:
    case space_alias_cycle:
    case space_parent_cycle:
    case space_prism_parent_cycle:
    case space_prism_separation_invalid:
    case space_portal_height_invalid:
    case space_portal_open_top_invalid:
        return true;
    case reference_kind_mismatch:
        return error.detail.subject_kind().view() == "aperture";
    default:
        return false;
    }
}

bool geometry_missing(const space_refusal& error) noexcept {
    if (error.refinement_status)
        return error.refinement_status != space_refinement_status::capacity_exceeded &&
               error.refinement_status != space_refinement_status::not_representable;
    const auto operation = error.detail.operation().view();
    if (operation == "PrepareBounds" || operation == "Patch")
        return false;
    switch (error.detail.reason) {
    case patch_unavailable:
    case reference_missing:
    case acquisition_incomplete:
    case space_prism_parent_mismatch:
    case space_prism_parent_footprint_missing:
    case support_space_missing:
        return true;
    case reference_kind_mismatch:
        return error.detail.subject_kind().view() != "aperture";
    default:
        return false;
    }
}

membership_status project_membership_refusal(const space_refusal& error) noexcept {
    if (error.detail.reason == out_of_memory || geometry_capacity(error))
        return membership_status::capacity_exceeded;
    if (geometry_precision_failure(error))
        return membership_status::not_representable;
    if (geometry_invalid(error) ||
        (error.detail.reason == surface_legacy_recipe_required && error.detail.field_path().view() != "Frame"))
        return membership_status::invalid;
    return membership_status::missing_geometry;
}

} // namespace khaoz::worlddata::map
