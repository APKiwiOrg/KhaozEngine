#include "water_query.hpp"

#include "paint_clip.hpp"
#include "water_column.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <bit>
#include <cstddef>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr auto empty_height = std::bit_cast<float>(std::uint32_t{0xffc00000U});

water_sample_status convert(membership_status status) {
    switch (status) {
    case membership_status::outside:
        return water_sample_status::dry;
    case membership_status::missing_geometry:
        return water_sample_status::missing_geometry;
    case membership_status::ambiguous:
        return water_sample_status::ambiguous;
    case membership_status::capacity_exceeded:
        return water_sample_status::capacity_exceeded;
    case membership_status::not_representable:
        return water_sample_status::not_representable;
    default:
        return water_sample_status::invalid;
    }
}

std::optional<water_region_fragment> fragment_of(const membership_cold_view& view,
                                                 const membership_occupied_part& part) {
    const auto make = [](const membership_occupied_part& identified) -> std::optional<water_region_fragment> {
        auto id = occupied_fragment(identified);
        if (id.empty())
            return std::nullopt;
        return water_region_fragment{std::move(id), identified.space, identified.floor, identified.ceiling};
    };
    if (!part.floor.role.empty() && !part.ceiling.role.empty())
        return make(part);
    auto identified = part;
    identify_cold_part(view, identified);
    return make(identified);
}

bool holds(paint::arithmetic& math, std::span<const wide_xz> polygon, const wide_xz& point) {
    for (std::size_t i = 0; i < polygon.size(); ++i)
        if (math.cross(polygon[i], polygon[(i + 1) % polygon.size()], point).sign() < 0)
            return false;
    return !polygon.empty();
}

bool holds(paint::arithmetic& math, const surface_triangle& triangle, const wide_xz& point) {
    const auto a = wide_point::from(triangle[0]).xz();
    const auto b = wide_point::from(triangle[1]).xz();
    const auto c = wide_point::from(triangle[2]).xz();
    const auto ab = math.cross(a, b, point).sign();
    const auto bc = math.cross(b, c, point).sign();
    const auto ca = math.cross(c, a, point).sign();
    return (ab >= 0 && bc >= 0 && ca >= 0) || (ab <= 0 && bc <= 0 && ca <= 0);
}

bool holds(paint::arithmetic& math, const water_query_entry::region& region, const wide_xz& point) {
    if (!region.semantic.empty())
        return std::ranges::any_of(region.semantic, [&](const auto& polygon) { return holds(math, polygon, point); });
    return std::ranges::any_of(region.triangles, [&](const auto& triangle) { return holds(math, triangle, point); });
}

bool contour_holds(paint::arithmetic& math, const water_query_entry::contour& contour, const wide_xz& point) {
    if (math.cross(contour.from, contour.to, point).sign() != 0)
        return false;
    const auto between = [&](const wide_rational& a, const wide_rational& b, const wide_rational& x) {
        return math.compare(a, b) <= 0 ? math.compare(a, x) <= 0 && math.compare(x, b) <= 0
                                       : math.compare(b, x) <= 0 && math.compare(x, a) <= 0;
    };
    return between(contour.from.x, contour.to.x, point.x) && between(contour.from.z, contour.to.z, point.z);
}

} // namespace

bool water_query_entry::contains(exact_xz point) const {
    const auto* domain_shape = shape();
    if (!domain_shape)
        return false;
    if (!pieces)
        return domain_shape->contains(point);
    for (const auto rank : pieces->containing(point))
        if (domain_shape->pieces[rank].contains(point))
            return true;
    return false;
}

std::optional<std::size_t> water_query_entry::fragment_rank(std::string_view id) const {
    const auto found = std::ranges::lower_bound(fragments, id, ordinal_less{}, &fragment::id);
    if (found == fragments.end() || found->id != id)
        return std::nullopt;
    return static_cast<std::size_t>(found - fragments.begin());
}

std::optional<water_region_kind> water_query_entry::classify(std::string_view fragment_id, exact_xz exact) const {
    const auto selected = fragment_rank(fragment_id);
    if (!selected)
        return std::nullopt;
    const auto& rows = fragments[*selected];
    const auto point = wide_xz::from(exact);
    if (!std::ranges::any_of(rows.parts, [&](const auto& part) { return water_geometry::ring_contains(part, point); }))
        return std::nullopt;

    paint::arithmetic math(*std::pmr::new_delete_resource());
    const auto holds_kind = [&](water_region_kind kind) {
        return std::ranges::any_of(
            rows.regions, [&](const auto& region) { return region.kind == kind && holds(math, region, point); });
    };
    if (holds_kind(water_region_kind::closed) ||
        std::ranges::any_of(rows.contours, [&](const auto& contour) { return contour_holds(math, contour, point); }))
        return water_region_kind::closed;
    return holds_kind(water_region_kind::free_surface) ? water_region_kind::free_surface
                                                       : water_region_kind::unresolved;
}

water_sample water_query::fail(membership_frame_point point, water_sample_status status,
                               std::optional<std::string> detail, const std::optional<space_refusal>& finding) const {
    return {status,
            point,
            {},
            {},
            {},
            empty_height,
            empty_height,
            empty_height,
            false,
            {},
            {},
            std::move(detail),
            view_.source().witness,
            digest_,
            {},
            {},
            finding,
            {}};
}

const water_query_entry* water_query::unavailable(exact_xz point) const {
    for (const auto rank : incomplete_.containing(point)) {
        const auto& body = bodies_[rank];
        if (!body.shape() || body.contains(point))
            return &body;
    }
    return nullptr;
}

water_sample water_query::wet_at(membership_frame_point point, exact_point exact,
                                 const membership_occupied_part& interval, bool column) const try {
    const water_query_entry* found = nullptr;
    const exact_xz xz{exact.x, exact.z};
    const auto consider = [&](std::size_t rank) -> std::optional<water_sample> {
        const auto& body = bodies_[rank];
        if (!body.shape())
            return fail(point, body.failure, "water body '" + std::string(body.authored->id) + "': " + body.detail,
                        body.finding);
        if (!body.contains(xz))
            return std::nullopt;
        if (body.effective && body.effective->status != water_body_status::complete)
            return fail(point, body.failure, body.detail, body.finding);
        if (found) {
            space_refusal finding(refusal_reason::water_bodies_overlap);
            finding.space_id = interval.space;
            finding.detail.space_id(interval.space).entity_id(found->authored->id).related_record_id(body.authored->id);
            return fail(point, water_sample_status::ambiguous, "ambiguous water bodies", finding);
        }
        found = &body;
        return std::nullopt;
    };
    if (const auto indexed = std::ranges::lower_bound(spatial_, interval.space, ordinal_less{}, &spatial_index::space);
        indexed != spatial_.end() && indexed->space == interval.space) {
        for (const auto rank : indexed->candidates.containing(xz))
            if (auto error = consider(rank); error)
                return std::move(*error);
    } else {
        for (const auto& row : std::ranges::equal_range(covers_, interval.space, ordinal_less{}, &cover::space))
            if (auto error = consider(row.rank); error)
                return std::move(*error);
    }

    if (found == nullptr) {
        auto dry = fail(point, water_sample_status::dry);
        dry.space = interval.space;
        if (has_effective_)
            dry.fragment = fragment_of(view_, interval);
        return dry;
    }

    auto free = true;
    auto upper = found->level;
    if (const auto& boundary = interval.upper; boundary && *boundary <= upper) {
        upper = *boundary;
        free = false;
    }
    const auto wet = column ? interval.lower < upper : interval.lower <= exact.y && exact.y < upper;
    const auto fragment = found->effective ? fragment_of(view_, interval) : std::nullopt;
    if (!wet) {
        auto dry = fail(point, water_sample_status::dry);
        dry.space = interval.space;
        dry.fragment = fragment;
        return dry;
    }
    if (fragment && found->effective) {
        if (const auto kind = found->classify(fragment->id, xz); kind) {
            if (*kind == water_region_kind::unresolved) {
                space_refusal failure(refusal_reason::acquisition_incomplete);
                failure.detail.entity_id(found->authored->id)
                    .space_id(interval.space)
                    .actual_text(std::string_view(fragment->id));
                return fail(point, water_sample_status::missing_geometry,
                            "water fragment '" + fragment->id + "' is unresolved", failure);
            }
            free = *kind == water_region_kind::free_surface;
        }
    }
    const auto lower_y = interval.lower.to_single();
    const auto upper_y = free ? found->nominal : upper.to_single();
    if (lower_y >= upper_y) {
        space_refusal failure(refusal_reason::geometry_not_representable);
        failure.detail.entity_id(found->authored->id).space_id(interval.space);
        return fail(point, water_sample_status::not_representable, "wet interval below float resolution", failure);
    }

    auto result = fail(point, water_sample_status::wet);
    result.body = found->authored->id;
    result.space = interval.space;
    result.medium = found->authored->medium;
    result.lower_y = lower_y;
    result.upper_y = upper_y;
    result.nominal_y = found->nominal;
    result.free = free;
    result.lower_boundary = interval.floor.owner;
    result.upper_boundary = free ? "water:" + std::string(found->authored->id) : std::string(interval.ceiling.owner);
    result.fragment = fragment;
    return result;
} catch (const paint::precision_error&) {
    return fail(point, water_sample_status::not_representable, "overflow",
                space_refusal(refusal_reason::geometry_not_representable));
} catch (const membership_cold_failure& error) {
    return fail(point, convert(error.status()), {}, error.reason());
}

water_sample water_query::from_observation(const membership_cold_observation& observation) const {
    auto result = fail(observation.presentation, convert(observation.status()), {}, observation.reason());
    result.overlap_owners = observation.overlap_owners;
    if (auto& finding = result.finding; finding && !result.overlap_owners.empty())
        finding->detail.space_ids(std::make_shared<const std::vector<std::string>>(result.overlap_owners.begin(),
                                                                                   result.overlap_owners.end()));
    if (observation.status() == membership_status::missing_geometry) {
        if (const auto* body = unavailable({observation.point.x, observation.point.z}))
            result = fail(observation.presentation, body->failure, body->detail, body->finding);
    } else if (observation.status() == membership_status::resolved && observation.selected) {
        result = wet_at(observation.presentation, observation.point, *observation.selected, false);
    }
    return result;
}

water_sample water_query::sample(membership_frame_point point, membership_cold_scratch& scratch) const {
    const fp::FpScope fp;
    membership_cold_result membership;
    query_cold_membership(view_, point, std::nullopt, {}, nullptr, false, false, scratch, membership);
    return from_observation(membership.observation);
}

water_sample water_query::sample_exact(exact_point point, membership_cold_scratch& scratch) const {
    const fp::FpScope fp;
    membership_cold_result membership;
    query_cold_membership(view_, {}, point, {}, nullptr, false, false, scratch, membership);
    auto result = from_observation(membership.observation);
    result.exact = point;
    return result;
}

std::vector<water_sample> water_query::column(membership_frame_point point, membership_cold_scratch& scratch) const {
    const fp::FpScope fp;
    membership_cold_result membership;
    query_cold_membership(view_, point, std::nullopt, {}, nullptr, true, false, scratch, membership);
    if (membership.observation.status() != membership_status::resolved &&
        membership.observation.status() != membership_status::outside)
        return {fail(point, convert(membership.observation.status()), {}, membership.observation.reason())};
    const auto rows = std::span(membership.column.begin(), membership.column.end());
    const auto column = water_column_parts(rows);
    if (const auto* overlap = std::get_if<water_column_overlap>(&column)) {
        space_refusal finding(refusal_reason::space_occupied_overlap);
        finding.detail.space_ids(
            std::make_shared<const std::vector<std::string>>(overlap->owners.begin(), overlap->owners.end()));
        auto sample = fail(point, water_sample_status::ambiguous, "ambiguous occupied spaces", finding);
        sample.overlap_owners.assign(overlap->owners.begin(), overlap->owners.end());
        return {std::move(sample)};
    }
    const auto& parts = std::get<std::vector<membership_occupied_part>>(column);
    std::vector<water_sample> result;
    result.reserve(parts.size());
    for (const auto& interval : parts) {
        auto floor = point;
        floor.y = interval.lower.to_single();
        auto tested = wet_at(floor, membership.observation.point, interval, true);
        if (tested.status != water_sample_status::dry && tested.status != water_sample_status::wet)
            return {std::move(tested)};
        if (tested.status == water_sample_status::wet)
            result.push_back(std::move(tested));
    }
    return result;
}

} // namespace khaoz::worlddata::map
