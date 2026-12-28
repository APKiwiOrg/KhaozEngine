#include "membership_prism.hpp"

#include "membership_byte_sizes.hpp"

#include "membership_prism_piece.hpp"
#include "membership_ring.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <exception>
#include <memory_resource>
#include <utility>

namespace khaoz::worlddata::map {

static_assert(!membership_byte_sizes::release_container_layout ||
              sizeof(membership_ring_storage) <= membership_byte_sizes::ring);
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

class scratch_limit final : public std::exception {};

class ring_workspace final : public std::pmr::memory_resource {
  public:
    ring_workspace(std::size_t bytes, membership_byte_refusal* refusal) noexcept
        : remaining_(bytes), refusal_(refusal) {}

  private:
    void* do_allocate(std::size_t bytes, std::size_t alignment) override {
        if (!reserve_membership_bytes(bytes, 1, remaining_, refusal_))
            throw scratch_limit{};
        return std::pmr::new_delete_resource()->allocate(bytes, alignment);
    }

    void do_deallocate(void* memory, std::size_t bytes, std::size_t alignment) override {
        std::pmr::new_delete_resource()->deallocate(memory, bytes, alignment);
        remaining_ += bytes;
    }

    bool do_is_equal(const std::pmr::memory_resource& other) const noexcept override { return this == &other; }

    std::size_t remaining_;
    membership_byte_refusal* refusal_;
};

std::optional<membership_prepare_failure> check_piece(const fp::FpScope& scope, std::span<const exact_xz> ring,
                                                      ring_pair_budget& pairs, std::size_t part,
                                                      std::pmr::memory_resource& scratch) {
    const auto fault = check_ring(scope, ring, pairs, scratch);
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

std::vector<const space_storey*> order_storeys(const map_effective_view& view) {
    std::vector<const space_storey*> by_id;
    by_id.reserve(view.building.storeys.size());
    for (const auto& storey : view.building.storeys)
        by_id.push_back(&storey);
    std::ranges::sort(by_id, [](const space_storey* a, const space_storey* b) {
        return a->id != b->id ? a->id < b->id : std::less{}(a, b);
    });
    return by_id;
}

bool prism_has_storey(const map_effective_view& view, std::span<const space_storey* const> by_id,
                      const prism_domain& prism) noexcept {
    if (!view.has_effective_context || !prism.storey_id)
        return false;
    const auto found = std::ranges::lower_bound(by_id, *prism.storey_id, {}, &space_storey::id);
    if (found == by_id.end() || (*found)->id != *prism.storey_id)
        return false;
    // A prism without an instance id never fits, while a storey without one fits an empty id.
    const auto& storey = **found;
    return storey.version == 1 && prism.instance_id && storey.instance.value_or("") == *prism.instance_id;
}

prism_polygon_result prepare_prism_rings(const fp::FpScope& scope, const water_domain& domain, std::size_t byte_limit,
                                         bool cold_checks, const resource_pose* pose,
                                         membership_byte_refusal* byte_refusal) try {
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
        !reserve_membership_bytes(count, membership_byte_sizes::ring, byte_limit, byte_refusal))
        return capacity;
    constexpr auto vertex_size = membership_byte_sizes::exact_xz + membership_byte_sizes::polygon_edge;
    if (!reserve_membership_bytes(vertices, vertex_size, byte_limit, byte_refusal))
        return capacity;
    std::vector<membership_ring_storage> result(count);
    // The released cold compilation has no byte allowance, and the vertex limit bounds what its sweep takes.
    ring_workspace scratch(cold_checks ? std::numeric_limits<std::size_t>::max() : byte_limit, byte_refusal);
    ring_pair_budget pairs;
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
        auto& row = result[i];
        row.vertices.resize(piece.size());
        row.edges.resize(piece.size());
        for (std::size_t j = 0; j < piece.size(); ++j)
            if (frame_world(ground_frame{domain.frame}, piece.address(j, true), row.vertices[j]) != exact_status::ok)
                return cold_checks
                           ? domain_failure(not_representable, refusal(refusal_reason::geometry_not_representable)
                                                                   .field_path(indexed_path(list, index).view())
                                                                   .index(index)
                                                                   .operation("water domain"))
                           : precision;
        if ((cold_checks || pose != nullptr) && piece.rectangle() == nullptr)
            if (const auto failure = check_piece(scope, row.vertices, pairs, i - domain.rects.size(), scratch))
                return *failure;
        if (winding(scope, row.vertices) < 0)
            std::ranges::reverse(row.vertices);
    }
    if (pose != nullptr) {
        for (auto& row : result)
            for (auto& vertex : row.vertices) {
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
        for (std::size_t i = 0; i < result.size(); ++i) {
            auto& row = result[i];
            if (const auto failure = check_piece(scope, row.vertices, world_pairs, i, scratch))
                return *failure;
            if (winding(scope, row.vertices) < 0)
                std::ranges::reverse(row.vertices);
        }
    }
    for (auto& row : result) {
        auto status =
            membership_polygon::prepare(scope, membership_polygon_kind::ring, row.vertices, row.edges, {}, row.polygon);
        if (status == exact_status::capacity) {
            if (!reserve_membership_bytes(row.vertices.size(), exact_affine::storage_bytes, byte_limit, byte_refusal))
                return capacity;
            const auto bytes = row.vertices.size() * exact_affine::storage_bytes;
            row.coefficients.resize(bytes);
            status = membership_polygon::prepare(scope, membership_polygon_kind::ring, row.vertices, row.edges,
                                                 row.coefficients, row.polygon);
        }
        if (status != exact_status::ok)
            return precision;
    }
    return result;
} catch (const scratch_limit&) {
    return capacity;
}

} // namespace khaoz::worlddata::map
