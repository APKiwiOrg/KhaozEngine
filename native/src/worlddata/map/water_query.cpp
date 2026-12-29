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

bool holds(paint::arithmetic& math, const water_region& region, const wide_xz& point) {
    if (!region.semantic.empty())
        return std::ranges::any_of(region.semantic, [&](const auto& polygon) { return holds(math, polygon, point); });
    return std::ranges::any_of(region.triangles, [&](const auto& triangle) { return holds(math, triangle, point); });
}

bool contour_holds(paint::arithmetic& math, const water_closed_contour& contour, const wide_xz& point) {
    if (math.cross(contour.from, contour.to, point).sign() != 0)
        return false;
    const auto between = [&](const wide_rational& a, const wide_rational& b, const wide_rational& x) {
        return math.compare(a, b) <= 0 ? math.compare(a, x) <= 0 && math.compare(x, b) <= 0
                                       : math.compare(b, x) <= 0 && math.compare(x, a) <= 0;
    };
    return between(contour.from.x, contour.to.x, point.x) && between(contour.from.z, contour.to.z, point.z);
}

} // namespace

void water_query_entry::index_geometry() {
    if (domain) {
        auto& index = pieces.emplace();
        for (std::size_t i = 0; i < domain->pieces.size(); ++i)
            index.add(i, &domain->pieces[i].extent());
        index.seal();
    }
    if (!effective || !effective->occupied)
        return;
    for (const auto& part : effective->occupied->parts) {
        auto id = occupied_fragment(
            {part.space, {}, {}, {}, part.lower.identity, part.upper.identity, part.path, part.parent, false});
        if (!id.empty())
            fragments[std::move(id)].parts.push_back(&part);
    }
    for (const auto& region : effective->regions.regions)
        if (region.fragment)
            fragments[region.fragment->id].regions.push_back(&region);
    for (const auto& contour : effective->regions.closed_contours)
        if (contour.fragment)
            fragments[*contour.fragment].contours.push_back(&contour);
}

bool water_query_entry::contains(exact_xz point) const {
    if (!domain || !pieces)
        return false;
    for (const auto rank : pieces->containing(point))
        if (domain->pieces[rank].contains(point))
            return true;
    return false;
}

std::optional<water_region_kind> water_query_entry::classify(std::string_view fragment_id, exact_xz exact) const {
    const auto selected = fragments.find(fragment_id);
    if (selected == fragments.end())
        return std::nullopt;
    const auto& rows = selected->second;
    const auto point = wide_xz::from(exact);
    if (!std::ranges::any_of(rows.parts,
                             [&](const auto* part) { return water_geometry::ring_contains(part->polygon, point); }))
        return std::nullopt;

    paint::arithmetic math(*std::pmr::new_delete_resource());
    const auto holds_kind = [&](water_region_kind kind) {
        return std::ranges::any_of(
            rows.regions, [&](const auto* region) { return region->kind == kind && holds(math, *region, point); });
    };
    if (holds_kind(water_region_kind::closed) ||
        std::ranges::any_of(rows.contours, [&](const auto* contour) { return contour_holds(math, *contour, point); }))
        return water_region_kind::closed;
    return holds_kind(water_region_kind::free_surface) ? water_region_kind::free_surface
                                                       : water_region_kind::unresolved;
}

void water_query_candidates::add(std::size_t rank, const membership_rect* extent) {
    if (last_ == rank)
        return;
    last_ = rank;
    if (extent) {
        bounded_.push_back(rank);
        extents_.push_back({wide_xz::from(extent->minimum), wide_xz::from(extent->maximum)});
    } else if (!first_unknown_) {
        first_unknown_ = rank;
    }
}

void water_query_candidates::seal() { index_.emplace(extents_); }

std::vector<std::size_t> water_query_candidates::containing(exact_xz point) const {
    auto known = index_ ? index_->containing(wide_xz::from(point)) : std::vector<std::size_t>{};
    for (auto& candidate : known)
        candidate = bounded_[candidate];
    if (first_unknown_) {
        const auto after = std::ranges::lower_bound(known, *first_unknown_);
        known.erase(after, known.end());
        known.push_back(*first_unknown_);
    }
    return known;
}

water_query::water_query(const membership_cold_view& view, std::vector<water_query_entry> entries, std::string digest)
    : view_(view), bodies_(std::move(entries)), digest_(std::move(digest)) {
    for (std::size_t rank = 0; rank < bodies_.size(); ++rank) {
        auto& body = bodies_[rank];
        body.index_geometry();
        const auto* extent = body.domain ? &body.domain->extent : nullptr;
        for (const auto& cover : body.authored->covers)
            by_space_[cover.id].add(rank, extent);
        if (body.effective) {
            has_effective_ = true;
            if (body.effective->status != water_body_status::complete)
                incomplete_.add(rank, extent);
        }
    }
    for (auto& [id, candidates] : by_space_)
        candidates.seal();
    incomplete_.seal();
}

water_sample water_query::fail(membership_frame_point point, water_sample_status status,
                               std::optional<std::string> detail) const {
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
            {}};
}

const water_query_entry* water_query::unavailable(exact_xz point) const {
    for (const auto rank : incomplete_.containing(point)) {
        const auto& body = bodies_[rank];
        if (!body.domain || body.contains(point))
            return &body;
    }
    return nullptr;
}

water_sample water_query::wet_at(membership_frame_point point, exact_point exact,
                                 const membership_occupied_part& interval, bool column) const try {
    const auto candidates = by_space_.find(interval.space);
    const water_query_entry* found = nullptr;
    const exact_xz xz{exact.x, exact.z};
    if (candidates != by_space_.end()) {
        for (const auto rank : candidates->second.containing(xz)) {
            const auto& body = bodies_[rank];
            if (!body.domain)
                return fail(point, body.failure, "water body '" + std::string(body.authored->id) + "': " + body.detail);
            if (!body.contains(xz))
                continue;
            if (const auto& prepared = body.effective; prepared && prepared->status != water_body_status::complete)
                return fail(point, body.failure, body.detail);
            if (found != nullptr)
                return fail(point, water_sample_status::ambiguous, "ambiguous water bodies");
            found = &body;
        }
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
            if (*kind == water_region_kind::unresolved)
                return fail(point, water_sample_status::missing_geometry,
                            "water fragment '" + fragment->id + "' is unresolved");
            free = *kind == water_region_kind::free_surface;
        }
    }
    const auto lower_y = interval.lower.to_single();
    const auto upper_y = free ? found->nominal : upper.to_single();
    if (lower_y >= upper_y)
        return fail(point, water_sample_status::not_representable, "wet interval below float resolution");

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
    return fail(point, water_sample_status::not_representable, "overflow");
} catch (const membership_cold_failure& error) {
    return fail(point, convert(error.status()));
}

water_sample water_query::from_observation(const membership_cold_observation& observation) const {
    auto result = fail(observation.presentation, convert(observation.status()));
    if (observation.status() == membership_status::missing_geometry) {
        if (const auto* body = unavailable({observation.point.x, observation.point.z}))
            result = fail(observation.presentation, body->failure, body->detail);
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
        return {fail(point, convert(membership.observation.status()))};
    const auto rows = std::span(membership.column.begin(), membership.column.end());
    const auto parts = water_column_parts(rows);
    if (!parts)
        return {fail(point, water_sample_status::ambiguous, "ambiguous occupied spaces")};
    std::vector<water_sample> result;
    result.reserve(parts->size());
    for (const auto& interval : *parts) {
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
