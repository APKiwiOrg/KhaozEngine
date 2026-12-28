#include "support_selection.hpp"
#include "common/fp_scope.hpp"

#include "ground_query.hpp"
#include "membership_cold_geometry.hpp"
#include "space_geometry.hpp"
#include "support_reach.hpp"
#include "worlddata/math/portable_math.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <new>
#include <numbers>
#include <stdexcept>
#include <tuple>

namespace khaoz::worlddata::map {
namespace {

using enum support_status;

support_status project(membership_status status) noexcept {
    switch (status) {
    case membership_status::resolved:
        return supported;
    case membership_status::outside:
        return no_support;
    case membership_status::missing_geometry:
        return missing_geometry;
    case membership_status::ambiguous:
        return ambiguous;
    case membership_status::capacity_exceeded:
        return capacity_exceeded;
    case membership_status::not_representable:
        return not_representable;
    case membership_status::pose_not_built:
        return pose_not_built;
    case membership_status::context_unprepared:
        return context_unprepared;
    default:
        return invalid;
    }
}

bool less_face(const support_face_key& a, const support_face_key& b) noexcept {
    const auto owner = ordinal_compare(a.owner, b.owner);
    if (owner != 0)
        return owner < 0;
    const auto patch = key_compare(a.patch, b.patch);
    if (patch != 0)
        return patch < 0;
    return std::tie(a.cell, a.parent, a.child, a.side) < std::tie(b.cell, b.parent, b.child, b.side);
}

bool slope_allows(const support_candidate& candidate, exact_value low, exact_value high,
                  std::optional<float> slope) noexcept {
    return candidate.height >= low && candidate.height <= high && candidate.normal.y > 0 &&
           (!slope || math::acosf(std::clamp(candidate.normal.y, -1.0F, 1.0F)) <= *slope);
}

std::vector<membership_bound_request> all_floor_cells(const map_effective_view& view, exact_xz point) {
    std::vector<const effective_surface*> floors;
    for (const auto& surface : view.surfaces)
        if (surface.ground.role == static_cast<std::uint8_t>(surface_role::support_floor))
            floors.push_back(&surface);
    std::ranges::sort(floors, ordinal_less{}, [](const auto* s) { return s->ground.id; });
    std::vector<membership_bound_request> result;
    for (const auto* surface : floors) {
        const auto cell = cold_value(cold_cell(*surface, point));
        const auto key = patch_for_cell(surface->ground.id, cell);
        const auto read = view.read(key);
        const auto patch = view.patch(key);
        if (patch.status != surface_patch_status::present && patch.status != surface_patch_status::known_empty) {
            if (read == nullptr)
                continue;
            space_refusal error{refusal_reason::patch_unavailable};
            error.detail.patch(key).surface_id(surface->ground.id);
            error.patch_status = patch.status;
            throw membership_cold_failure{membership_status::missing_geometry, error};
        }
        if (patch.payload != nullptr)
            result.push_back({{static_cast<std::size_t>(read - view.reads.data()), slot_cell(cell.x, cell.z)}, {}});
    }
    return result;
}

std::optional<support_candidate> intersect(const membership_bound_context& context, membership_cell_demand cell,
                                           exact_xz point, const std::optional<support_face_key>& current) {
    const auto* shape = context.physical(cell);
    if (shape == nullptr)
        throw unprepared_membership(context.view(), cell, "Faces");
    std::array<face_height, 4 * max_parent_children> found;
    const auto result = ground_cell_heights(*shape, cell.slot, point, found);
    if (result.status == answer_status::not_representable)
        throw membership_cold_failure{membership_status::not_representable, {}};
    std::optional<support_candidate> first;
    for (const auto& row : std::span{found}.first(result.count)) {
        const auto& face = shape->faces[row.face];
        const auto patch = context.view().reads[cell.read].key;
        const support_face_key key{patch.surface_id, patch, face.slot_cell, face.parent, face.child};
        if (!first || current == key || (current != first->face && less_face(key, first->face)))
            first = support_candidate{key, row.height, face.normal, {}, {}};
    }
    return first;
}

std::vector<const topology_record*> covering_footprints(const membership_cold_view& input, exact_xz point) {
    std::vector<const topology_record*> result;
    for (const auto* row : input.footprints()) {
        auto found = footprint_cell(input.indexed(), std::get<space_footprint>(row->value), point);
        if (const auto* slot = std::get_if<std::optional<std::int32_t>>(&found)) {
            if (*slot)
                result.push_back(row);
        } else if (std::holds_alternative<posed_geometry>(found)) {
            throw membership_cold_failure{membership_status::pose_not_built, {}};
        } else if (std::holds_alternative<exact_status>(found)) {
            throw membership_cold_failure{membership_status::not_representable, {}};
        } else {
            const auto& detail = std::get<refusal>(found);
            space_refusal failure{detail.reason};
            failure.detail = detail;
            throw membership_cold_failure{membership_status::missing_geometry, failure};
        }
    }
    return result;
}

bool admitted_scope(const space_scope& scope, const membership_frame_point& point, std::optional<exact_point> exact) {
    if (exact) {
        const auto admitted = exact_admission(scope, *exact);
        if (const auto* inside = std::get_if<bool>(&admitted))
            return *inside;
        throw membership_cold_failure{membership_status::not_representable, {}};
    }
    return point.x >= scope.minimum.x && point.x <= scope.maximum.x && point.z >= scope.minimum.z &&
           point.z <= scope.maximum.z && (!scope.min_y || point.y >= *scope.min_y) &&
           (!scope.max_y || point.y <= *scope.max_y);
}

} // namespace

support_outcome select_support(const membership_cold_view& input, const support_request& request,
                               bool named_surface_only, std::optional<exact_point> exact,
                               const membership_bound_context* shared) {
    const auto& view = input.source();
    const fp::FpScope fp;
    const auto fail = [&](support_status status, std::optional<space_refusal> failure = {}) {
        return support_outcome{{status, view.witness, {}, 0, {}, {}, {}, {}, failure}, {}};
    };
    const auto fail_membership = [&](membership_cold_observation& observation) {
        auto answer = fail(project(observation.status), observation.refusal);
        answer.result.overlap_owners = std::move(observation.overlap_owners);
        return answer;
    };
    const auto supported_result = [&](const support_candidate& candidate) {
        return support_result{supported,
                              view.witness,
                              candidate.face,
                              candidate.height.to_single(),
                              candidate.normal,
                              {},
                              candidate.space,
                              candidate.via,
                              {}};
    };

    if (request.point.frame != view.scope.frame)
        throw std::invalid_argument("support point frame differs from its acquired frame");
    if (!finite(request.point) || !std::isfinite(request.step_up) || !std::isfinite(request.drop_down) ||
        request.step_up < 0 || request.drop_down < 0 || (named_surface_only && !request.surface) ||
        (request.slope &&
         (!std::isfinite(*request.slope) || *request.slope < 0 || *request.slope > std::numbers::pi_v<float> / 2)))
        return fail(invalid);
    if (view.status == space_acquire_status::capacity_exceeded)
        return fail(capacity_exceeded);
    if (view.status == space_acquire_status::not_representable)
        return fail(not_representable);
    if (view.status == space_acquire_status::incomplete)
        return fail(missing_geometry, space_refusal{refusal_reason::acquisition_incomplete});
    try {
        exact_point point;
        if (exact)
            point = *exact;
        else if (observer_world(request.point, point) != exact_status::ok)
            return fail(not_representable);
        exact_value up, down, low, high;
        if (exact_value::from_single(request.step_up, up) != exact_status::ok ||
            exact_value::from_single(request.drop_down, down) != exact_status::ok ||
            point.y.subtract(down, low) != exact_status::ok || point.y.add(up, high) != exact_status::ok)
            return fail(not_representable);
        if (!admitted_scope(view.scope, request.point, exact))
            return fail(missing_geometry);

        const auto xz = horizontal(point);
        const auto floors = all_floor_cells(view, xz);
        auto membership = query_cold_membership(input, request.point, exact, floors, shared, false, shared != nullptr);
        const auto* context = shared != nullptr ? shared : membership.prepared ? &*membership.prepared : nullptr;
        if (!membership.context_available || context == nullptr)
            return fail_membership(membership.observation);
        std::vector<support_candidate> intersections;
        for (const auto& floor : floors) {
            if (auto hit = intersect(*context, floor.cell, xz, request.current)) {
                if (intersections.size() >= static_cast<std::size_t>(view.scope.limits.support_intersections)) {
                    space_refusal reason{refusal_reason::work_capacity_exceeded};
                    reason.detail.budget("MaxSupportIntersections")
                        .actual_count(static_cast<std::int64_t>(intersections.size()) + 1)
                        .limit(view.scope.limits.support_intersections);
                    return fail(capacity_exceeded, reason);
                }
                intersections.push_back(*hit);
            }
        }
        if (membership.observation.status != membership_status::resolved &&
            membership.observation.status != membership_status::outside)
            return fail_membership(membership.observation);

        const auto footprints = covering_footprints(input, xz);
        if (named_surface_only) {
            const auto face = std::ranges::find_if(intersections,
                                                   [&](const auto& row) { return row.face.owner == *request.surface; });
            if (face == intersections.end())
                return fail(no_support);
            const auto footprint = std::ranges::find_if(footprints, [&](const auto* row) {
                return std::get<space_footprint>(row->value).lower.surface_id == request.surface;
            });
            auto selected = *face;
            if (footprint != footprints.end())
                selected.space = support_owner(input, std::get<space_footprint>((*footprint)->value).space);
            if (!input.prisms().empty()) {
                auto at =
                    query_cold_membership(input, request.point, exact_point{xz.x, selected.height, xz.z}, {}, context);
                if (at.observation.status != membership_status::resolved &&
                    at.observation.status != membership_status::outside)
                    return fail_membership(at.observation);
                selected.space = at.observation.space;
            }
            return {supported_result(selected), {selected}};
        }

        const auto space = request.space ? request.space : membership.observation.space;
        if (!space)
            return fail(no_support);
        const auto index = input.spaces().find(*space);
        if (index == no_space) {
            space_refusal reason{refusal_reason::support_space_missing};
            reason.space_id = *space;
            return fail(missing_geometry, reason);
        }
        const auto& index_row = input.spaces()[index];
        const auto anchor =
            std::ranges::find_if(view.records, [&](const auto& entry) { return entry.reference.id == *space; });
        if (anchor == view.records.end())
            return fail(missing_geometry);
        const auto owner = support_owner(input, anchor->reference);
        const auto reach = support_reachable(fp, input, owner, footprints, xz);
        const auto room = std::get<space_record>(index_row.record->value).kind == space_kind::room;
        membership_cold_column column;
        if (room) {
            auto occupied = query_cold_membership(input, request.point, exact, {}, context, true);
            if (occupied.observation.status != membership_status::resolved &&
                occupied.observation.status != membership_status::outside)
                return fail_membership(occupied.observation);
            column = std::move(occupied.column);
        }

        std::vector<support_candidate> eligible;
        for (auto hit : intersections) {
            if (request.surface && hit.face.owner != *request.surface)
                continue;
            if (room && std::ranges::any_of(column, [&](const auto& part) {
                    return part.owner == owner && hit.height >= part.lower && (!part.upper || hit.height < *part.upper);
                })) {
                auto at = query_cold_membership(input, request.point, exact_point{xz.x, hit.height, xz.z}, {}, context);
                if (at.observation.status != membership_status::resolved)
                    return fail_membership(at.observation);
                if (at.observation.space == owner && slope_allows(hit, low, high, request.slope)) {
                    hit.space = owner;
                    eligible.push_back(hit);
                }
                continue;
            }
            for (const auto* row : footprints) {
                const auto& footprint = std::get<space_footprint>(row->value);
                if ((footprint.lower.kind != bound_kind::support_floor &&
                     footprint.lower.kind != bound_kind::legacy_exterior_v1) ||
                    footprint.lower.surface_id != hit.face.owner)
                    continue;
                const auto candidate_owner = support_owner(input, footprint.space);
                const auto via = reach.find(candidate_owner);
                if (via == reach.end() || !slope_allows(hit, low, high, request.slope))
                    continue;
                hit.space = candidate_owner;
                hit.via = via->second;
                eligible.push_back(hit);
                break;
            }
        }
        std::ranges::sort(eligible, [](const auto& a, const auto& b) {
            return a.height == b.height ? less_face(a.face, b.face) : a.height > b.height;
        });
        if (!eligible.empty()) {
            const auto stop =
                std::ranges::find_if(eligible, [&](const auto& row) { return row.height != eligible.front().height; });
            const auto highest = std::span{eligible.data(), static_cast<std::size_t>(stop - eligible.begin())};
            if (!one_support_seam_owner(fp, input, highest, xz))
                return {fail(ambiguous, space_refusal{refusal_reason::space_support_coincident}).result,
                        std::move(eligible)};
            const auto current =
                std::ranges::find(highest, request.current, [](const auto& row) { return std::optional{row.face}; });
            const auto answer = supported_result(current == highest.end() ? highest.front() : *current);
            return {answer, std::move(eligible)};
        }
        if (const auto& legacy = membership.observation.legacy;
            legacy && membership.observation.space == owner &&
            (!request.surface || *request.surface == legacy->patch.surface_id)) {
            const auto* patch = view.read(legacy->patch);
            const auto read = static_cast<std::size_t>(patch - view.reads.data());
            const membership_context_bound bound{membership_bound_request{{read, legacy->slot}, {}}, legacy};
            const auto y = cold_bound_height(fp, *context, bound, xz);
            if (y && *y >= low && *y <= high)
                return {{legacy_fallback, view.witness, {}, y->to_single(), {}, legacy, owner, {}, {}}, {}};
        }
        return fail(no_support);
    } catch (const membership_cold_failure& failure) {
        return fail(project(failure.status), failure.reason);
    } catch (const std::bad_alloc&) {
        return fail(capacity_exceeded);
    }
}

support_candidate_buffer copy_support_candidates(const support_outcome& result,
                                                 std::span<support_candidate> into) noexcept {
    const auto written = std::min(into.size(), result.candidates.size());
    std::copy_n(result.candidates.begin(), written, into.begin());
    return {written == result.candidates.size() ? result.result.status : capacity_exceeded, written,
            result.candidates.size(), result.result.witness};
}

} // namespace khaoz::worlddata::map
