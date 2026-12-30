#include "surface_scope.hpp"

#include "map_text.hpp"
#include "normal_form.hpp"
#include "refusal_error.hpp"
#include "root_surfaces.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <new>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

struct named_limit {
    std::string_view name;
    std::int32_t value;
};

struct named_number {
    std::string_view name;
    float value;
};

refusal number_refusal(reason code, named_number number) {
    return refusal(code).field_path(number.name).actual_number(static_cast<double>(number.value));
}

/// C#'s order of the limits differs from the order in which the digest writes them.
std::optional<refusal> check_limits(const space_query_limits& limits) {
    const auto refused = [](std::string_view prefix, std::span<const named_limit> rows) -> std::optional<refusal> {
        for (const auto& [name, value] : rows)
            if (value < 0)
                return refusal(reason::value_outside_range)
                    .field_path(std::string_view(std::string(prefix).append(name)))
                    .actual_integer(value)
                    .minimum_integer(0);
        return std::nullopt;
    };
    const std::array query{named_limit{"MaxCandidatePatches", limits.candidate_patches},
                           named_limit{"MaxPageReads", limits.page_reads},
                           named_limit{"MaxInspectedFaces", limits.inspected_faces},
                           named_limit{"MaxSupportIntersections", limits.support_intersections},
                           named_limit{"MaxRecordReads", limits.record_reads},
                           named_limit{"MaxRecordDepth", limits.record_depth}};
    if (auto found = refused("Limits.", query))
        return found;
    if (!limits.refinement)
        return std::nullopt;
    const auto& reads = *limits.refinement;
    const std::array refinement{
        named_limit{"MaxSourceFacesPerBound", reads.source_faces_per_bound},
        named_limit{"MaxPairChecks", reads.pair_checks},
        named_limit{"MaxRefinementFaces", reads.faces},
        named_limit{"MaxRefinementVertices", reads.vertices},
        named_limit{"MaxContextPatches", reads.context_patches},
        named_limit{"MaxContextFaces", reads.context_faces},
    };
    return refused("Limits.Refinement.", refinement);
}

std::optional<refusal> check(const space_scope& scope) {
    const std::array corners{named_number{"LocalMin.X", scope.minimum.x}, named_number{"LocalMin.Y", scope.minimum.z},
                             named_number{"LocalMax.X", scope.maximum.x}, named_number{"LocalMax.Y", scope.maximum.z}};
    for (const auto& corner : corners)
        if (!std::isfinite(corner.value))
            return number_refusal(reason::value_nonfinite, corner);
    if (scope.minimum.x > scope.maximum.x)
        return number_refusal(reason::bounds_invalid, corners[2]).minimum_number(static_cast<double>(scope.minimum.x));
    if (scope.minimum.z > scope.maximum.z)
        return number_refusal(reason::bounds_invalid, corners[3]).minimum_number(static_cast<double>(scope.minimum.z));
    if (scope.min_y && !std::isfinite(*scope.min_y))
        return number_refusal(reason::value_nonfinite, {"MinY", *scope.min_y});
    if (scope.max_y && !std::isfinite(*scope.max_y))
        return number_refusal(reason::value_nonfinite, {"MaxY", *scope.max_y});
    if (scope.min_y && scope.max_y && *scope.min_y > *scope.max_y)
        return number_refusal(reason::bounds_invalid, {"MaxY", *scope.max_y})
            .minimum_number(static_cast<double>(*scope.min_y));
    for (const auto role : scope.roles)
        if (role > surface_role::paint_override)
            return refusal(reason::schema_enum_unsupported)
                .field_path("Roles")
                .actual_integer(static_cast<std::int64_t>(role))
                .enum_type("MapSurfaceRole");
    if (scope.space_ids)
        for (const auto id : *scope.space_ids)
            if (blank(id))
                return refusal(reason::schema_value_required).field_path("SpaceIds").actual_text(id);
    return check_limits(scope.limits);
}

void write_scope(form_writer& out, const space_scope& scope) {
    const auto bits = [&](float value) { out.integer(std::bit_cast<std::int32_t>(value)); };
    out.text("kemap/scope-request/1");
    out.integer(scope.frame.x);
    out.integer(scope.frame.z);
    for (const auto value : {scope.minimum.x, scope.minimum.z, scope.maximum.x, scope.maximum.z})
        bits(value);
    for (const auto& value : {scope.min_y, scope.max_y})
        value ? bits(*value) : out.null();
    out.array([&] {
        for (const auto role : {surface_role::support_floor, surface_role::ceiling, surface_role::paint_override})
            if (std::ranges::find(scope.roles, role) != scope.roles.end())
                out.integer(static_cast<std::int64_t>(role));
    });
    if (scope.space_ids) {
        std::vector ids(scope.space_ids->begin(), scope.space_ids->end());
        std::ranges::sort(ids, ordinal_less{});
        const auto repeated = std::ranges::unique(ids);
        ids.erase(repeated.begin(), repeated.end());
        out.array([&] {
            for (const auto id : ids)
                out.text(id);
        });
    } else {
        out.null();
    }
    const auto& limits = scope.limits;
    for (const auto limit : {limits.candidate_patches, limits.inspected_faces, limits.support_intersections,
                             limits.page_reads, limits.record_reads, limits.record_depth})
        out.integer(limit);
    if (const auto& reads = limits.refinement)
        for (const auto limit : {reads->source_faces_per_bound, reads->pair_checks, reads->faces, reads->vertices,
                                 reads->context_patches, reads->context_faces})
            out.integer(limit);
}

} // namespace

std::optional<refusal> check_scope(const space_scope& scope) noexcept {
    try {
        return check(scope);
    } catch (...) {
        return refusal(reason::out_of_memory);
    }
}

std::variant<std::string, refusal> scope_digest(const space_scope& scope) noexcept {
    try {
        const fp::FpScope document_fp;
        std::string buffer;
        auto hash = digest_stream("");
        form_writer out(document_fp, buffer, member_order::written, hash);
        out.array([&] { write_scope(out, scope); });
        out.flush();
        return hex_text(hash.digest());
    } catch (...) {
        return refusal(reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
