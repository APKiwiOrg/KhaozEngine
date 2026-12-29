#include "membership_prism.hpp"

#include "membership_byte_sizes.hpp"

#include "membership_prism_piece.hpp"
#include "membership_ring.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <cmath>
#include <memory_resource>
#include <utility>

namespace khaoz::worlddata::map {

static_assert(sizeof(membership_polygon) <= membership_byte_sizes::polygon);
static_assert(sizeof(exact_xz) <= membership_byte_sizes::exact_xz);
static_assert(sizeof(membership_polygon_edge) <= membership_byte_sizes::polygon_edge);
namespace {

using enum membership_prepare_status;

const membership_prepare_failure precision{not_representable, {}};
const membership_prepare_failure capacity{capacity_exceeded, {}};

membership_prepare_failure domain_failure(membership_prepare_status status, refusal cause) noexcept {
    space_refusal reason{cause.reason};
    reason.detail = std::move(cause);
    return {status, std::move(reason)};
}

refusal domain_budget(std::string_view budget, std::size_t actual, std::size_t limit) noexcept {
    return refusal(refusal_reason::work_capacity_exceeded)
        .budget(budget)
        .actual_count(static_cast<std::int64_t>(actual))
        .limit(static_cast<std::int64_t>(limit));
}

std::optional<membership_prepare_failure> ring_failure(ring_fault fault, const ring_pair_budget& pairs,
                                                       std::size_t part) noexcept {
    if (fault == ring_fault::none)
        return std::nullopt;
    if (fault == ring_fault::pair_capacity)
        return domain_failure(capacity_exceeded, domain_budget("WaterDomainPairChecks", pairs.charged, pairs.limit));
    const auto index = static_cast<std::int32_t>(part);
    return domain_failure(invalid,
                          refusal(fault == ring_fault::zero_area ? refusal_reason::water_domain_zero_area
                                                                 : refusal_reason::water_domain_self_intersects)
                              .field_path(indexed_path("Rings", index).view())
                              .index(index)
                              .subject_kind("ring"));
}

int winding(const fp::FpScope& scope, std::span<const exact_xz> ring) noexcept {
    const auto lowest =
        std::ranges::min_element(ring, [](exact_xz a, exact_xz b) { return a.x < b.x || (a.x == b.x && a.z < b.z); });
    const auto before = lowest == ring.begin() ? ring.end() - 1 : lowest - 1;
    const auto after = lowest == ring.end() - 1 ? ring.begin() : lowest + 1;
    return exact_affine::orientation(scope, *before, *lowest, *after).sign;
}

} // namespace

std::optional<refusal> prism_payload_refusal(std::string_view id, const prism_domain& prism) noexcept {
    const bool lower_finite = std::isfinite(prism.lower_y);
    const bool both_finite = lower_finite && std::isfinite(prism.upper_y);
    if (both_finite && prism.lower_y < prism.upper_y)
        return std::nullopt;
    auto finding =
        refusal(both_finite ? refusal_reason::space_prism_separation_invalid : refusal_reason::value_nonfinite)
            .record_id(id)
            .space_id(prism.space.id)
            .resolution_status(invalid_resolution)
            .field_path(lower_finite ? "UpperY" : "LowerY")
            .actual_number(static_cast<double>(lower_finite ? prism.upper_y : prism.lower_y));
    if (both_finite)
        finding.minimum_number(static_cast<double>(prism.lower_y)).maximum_number(static_cast<double>(prism.upper_y));
    return finding;
}

std::size_t prism_vertex_count(const water_domain& domain) noexcept {
    std::size_t total = 4 * domain.rects.size();
    for (const auto ring : domain.rings)
        total += ring.size();
    return total;
}

lattice_result<prism_height_pair> placed_prism_heights(const fp::FpScope& scope, const prism_domain& prism,
                                                       const resource_pose* pose) noexcept {
    exact_value low, high;
    if (exact_value::from_single(prism.lower_y, low) != exact_status::ok ||
        exact_value::from_single(prism.upper_y, high) != exact_status::ok)
        return exact_status::overflow;
    if (pose != nullptr) {
        const auto assign = [&](exact_value& height) -> lattice_result<exact_value> {
            auto world = pose->height(scope, height);
            if (const auto* value = std::get_if<exact_value>(&world))
                height = *value;
            return world;
        };
        for (auto* height : {&low, &high}) {
            auto world = assign(*height);
            if (auto* failure = std::get_if<refusal>(&world))
                return std::move(*failure);
            if (const auto* status = std::get_if<exact_status>(&world))
                return *status;
        }
    }
    if (low >= high)
        return refusal(refusal_reason::space_prism_separation_invalid)
            .field_path("UpperY")
            .minimum_number(low.to_double(scope))
            .maximum_number(high.to_double(scope));
    return prism_height_pair{low, high};
}

membership_prism_storeys::membership_prism_storeys(const map_effective_view& view,
                                                   std::span<const topology_record* const> records,
                                                   std::size_t prisms) {
    static_assert(sizeof(named_storey) <= membership_byte_sizes::prism_storey);
    if (!view.has_effective_context)
        return;
    rows_.reserve(prisms);
    for (const auto* record : records)
        if (record != nullptr)
            if (const auto* prism = std::get_if<prism_domain>(&record->value); prism != nullptr && prism->storey_id)
                rows_.push_back({*prism->storey_id});
    std::ranges::sort(rows_, {}, &named_storey::id);
    const auto repeated = std::ranges::unique(rows_, {}, &named_storey::id);
    rows_.erase(repeated.begin(), repeated.end());
    for (const auto& storey : view.building.storeys) {
        const auto row = std::ranges::lower_bound(rows_, storey.id, {}, &named_storey::id);
        if (row != rows_.end() && row->id == storey.id && row->first == nullptr)
            row->first = &storey;
    }
}

const space_storey* membership_prism_storeys::find(std::string_view id) const noexcept {
    const auto row = std::ranges::lower_bound(rows_, id, {}, &named_storey::id);
    return row == rows_.end() || row->id != id ? nullptr : row->first;
}

bool membership_prism_storeys::fits(const map_effective_view& view, const prism_domain& prism) const noexcept {
    if (!view.has_effective_context || !prism.storey_id)
        return false;
    const auto* storey = find(*prism.storey_id);
    // A prism without an instance id never fits, while a storey without one fits an empty id.
    return storey != nullptr && storey->version == 1 && prism.instance_id &&
           storey->instance.value_or("") == *prism.instance_id;
}

bool membership_prism_rings::contains(const fp::FpScope& scope, exact_xz point) const noexcept {
    return std::ranges::any_of(polygons, [&](const auto& polygon) { return polygon.contains(scope, point); });
}

prism_polygon_result prepare_prism_rings(const fp::FpScope& scope, const water_domain& domain, std::size_t byte_limit,
                                         bool cold_checks, const resource_pose* pose,
                                         membership_byte_refusal* byte_refusal) {
    const auto count = domain.rects.size() + domain.rings.size();
    const auto vertices = prism_vertex_count(domain);
    if (cold_checks) {
        if (count > max_prism_pieces)
            return domain_failure(capacity_exceeded,
                                  domain_budget("WaterDomainPieces", count, max_prism_pieces).field_path("Domain"));
        if (vertices > max_prism_vertices)
            return domain_failure(
                capacity_exceeded,
                domain_budget("WaterDomainVertices", vertices, max_prism_vertices).field_path("Domain"));
        if (count == 0)
            return domain_failure(invalid,
                                  refusal(refusal_reason::water_domain_empty).field_path("Domain").actual_count(0));
    }
    if (count > max_prism_pieces || vertices > max_prism_vertices ||
        !reserve_membership_bytes(count, membership_byte_sizes::polygon, byte_limit, byte_refusal))
        return capacity;
    constexpr auto vertex_size = membership_byte_sizes::exact_xz + membership_byte_sizes::polygon_edge;
    if (!reserve_membership_bytes(vertices, vertex_size, byte_limit, byte_refusal))
        return capacity;
    // The preflight of a prepared scene has bounded the pairs of a domain, so only a cold question sweeps with a
    // budget.
    const auto check_piece = [&](std::span<const exact_xz> ring, ring_pair_budget& pairs, std::size_t part) {
        const auto fault = cold_checks ? check_ring(scope, ring, pairs, *std::pmr::new_delete_resource())
                                       : check_admitted_ring(scope, ring);
        return ring_failure(fault, pairs, part);
    };
    membership_prism_rings result;
    result.vertices.resize(vertices);
    result.edges.resize(vertices);
    result.polygons.resize(count);
    ring_pair_budget pairs;
    std::size_t first = 0;
    for (std::size_t i = 0; i < count; ++i) {
        const membership_prism_piece piece{domain, i};
        const bool rectangle = piece.rectangle() != nullptr;
        const auto index = static_cast<std::int32_t>(rectangle ? i : i - domain.rects.size());
        const std::string_view list = rectangle ? "Rects" : "Rings";
        if (cold_checks || pose != nullptr) {
            if (const auto* box = piece.rectangle();
                box != nullptr && (box->min_x >= box->max_x || box->min_z >= box->max_z)) {
                return domain_failure(invalid, refusal(refusal_reason::bounds_invalid)
                                                   .field_path(indexed_path(list, index).view())
                                                   .index(index)
                                                   .subject_kind("rect"));
            }
            if (piece.size() < 3)
                return domain_failure(invalid, refusal(refusal_reason::value_outside_range)
                                                   .field_path(indexed_path(list, index, ".Vertices").view())
                                                   .index(index)
                                                   .actual_count(static_cast<std::int64_t>(piece.size()))
                                                   .minimum_integer(3));
        }
        const auto ring = std::span{result.vertices}.subspan(first, piece.size());
        first += piece.size();
        for (std::size_t j = 0; j < ring.size(); ++j)
            if (frame_world(ground_frame{domain.frame}, piece.address(j, true), ring[j]) != exact_status::ok)
                return cold_checks
                           ? domain_failure(not_representable, refusal(refusal_reason::geometry_not_representable)
                                                                   .field_path(indexed_path(list, index).view())
                                                                   .index(index)
                                                                   .operation("water domain"))
                           : precision;
        if ((cold_checks || pose != nullptr) && piece.rectangle() == nullptr)
            if (const auto failure = check_piece(ring, pairs, i - domain.rects.size()))
                return *failure;
        if (winding(scope, ring) < 0)
            std::ranges::reverse(ring);
    }
    if (pose != nullptr) {
        for (auto& vertex : result.vertices) {
            auto world = pose->xz(scope, vertex);
            if (auto* failure = std::get_if<refusal>(&world)) {
                space_refusal reason{failure->reason};
                reason.detail = std::move(*failure);
                return membership_prepare_failure{not_representable, std::move(reason)};
            }
            const auto* point = std::get_if<exact_xz>(&world);
            if (point == nullptr)
                return precision;
            vertex = *point;
        }
        ring_pair_budget world_pairs;
        first = 0;
        for (std::size_t i = 0; i < count; ++i) {
            const auto size = membership_prism_piece{domain, i}.size();
            const auto ring = std::span{result.vertices}.subspan(first, size);
            first += size;
            if (const auto failure = check_piece(ring, world_pairs, i))
                return *failure;
            if (winding(scope, ring) < 0)
                std::ranges::reverse(ring);
        }
    }
    first = 0;
    for (std::size_t i = 0; i < count; ++i) {
        const auto size = membership_prism_piece{domain, i}.size();
        if (membership_polygon::prepare(
                scope, membership_polygon_kind::ring, std::span{result.vertices}.subspan(first, size),
                std::span{result.edges}.subspan(first, size), result.polygons[i]) != exact_status::ok)
            return precision;
        first += size;
    }
    return result;
}

} // namespace khaoz::worlddata::map
