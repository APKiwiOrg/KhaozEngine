#include "membership_prism.hpp"

#include "membership_prism_piece.hpp"
#include "membership_ring.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <array>
#include <exception>
#include <memory_resource>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using enum membership_prepare_status;

constexpr std::size_t max_pieces = 65'536;
constexpr std::size_t max_vertices = 262'144;
const membership_prepare_failure bad{invalid, {}};
const membership_prepare_failure precision{not_representable, {}};
const membership_prepare_failure capacity{capacity_exceeded, {}};

membership_prepare_failure domain_failure(membership_prepare_status status, refusal_reason reason,
                                          std::string_view field) noexcept {
    space_refusal detail{reason};
    detail.detail.field_path(field);
    return {status, detail};
}

membership_prepare_failure domain_budget(std::string_view budget, std::size_t actual, std::size_t limit) noexcept {
    space_refusal detail{refusal_reason::work_capacity_exceeded};
    detail.detail.field_path("Domain")
        .budget(budget)
        .actual_count(static_cast<std::int64_t>(actual))
        .limit(static_cast<std::int64_t>(limit));
    return {capacity_exceeded, detail};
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
        return domain_budget("WaterDomainPairChecks", pairs.charged, pairs.limit);
    const auto index = static_cast<std::int32_t>(part);
    auto answer = domain_failure(invalid,
                                 fault == ring_fault::zero_area ? refusal_reason::water_domain_zero_area
                                                                : refusal_reason::water_domain_self_intersects,
                                 indexed_path("Rings", index).view());
    answer.reason->detail.index(index).subject_kind("ring");
    return answer;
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

std::optional<membership_prepare_failure> check_prism_domain(const fp::FpScope& scope, const water_domain& domain,
                                                             const resource_pose* pose, std::size_t scratch_bytes,
                                                             membership_byte_refusal* byte_refusal) try {
    ring_workspace workspace(scratch_bytes, byte_refusal);
    const auto pieces = domain.rects.size() + domain.rings.size();
    if (pieces == 0)
        return bad;
    if (pieces > max_pieces)
        return capacity;
    std::size_t pairs = 0;
    ring_pair_budget work;
    std::array<exact_xz, 4> few{};
    std::pmr::vector<exact_xz> many(&workspace);
    for (std::size_t i = 0; i < pieces; ++i) {
        const membership_prism_piece piece{domain, i};
        const auto count = piece.size();
        if (count < 3)
            return bad;
        if (count > max_vertices || count > (ring_pair_budget::maximum - pairs) / count)
            return capacity;
        pairs += count * count;
        if (const auto* r = piece.rectangle(); r != nullptr && (r->min_x >= r->max_x || r->min_z >= r->max_z))
            return bad;
        if (count > few.size())
            many.resize(count);
        auto vertices = count <= few.size() ? std::span{few}.first(count) : std::span{many};
        const auto frame = ground_frame{domain.frame};
        const auto convert = [&](std::size_t vertex) {
            auto& point = vertices[vertex];
            if (membership_world(frame, piece.address(vertex), point) != exact_status::ok)
                return false;
            if (pose != nullptr) {
                const auto placed = pose->xz(scope, point);
                if (const auto* error = std::get_if<refusal>(&placed);
                    error != nullptr && error->reason == refusal_reason::out_of_memory)
                    throw std::bad_alloc{};
                const auto* value = std::get_if<exact_xz>(&placed);
                if (value == nullptr)
                    return false;
                point = *value;
            }
            return true;
        };
        if (!convert(0) || !convert(1) || !convert(2))
            return precision;
        if (ring_corner_folds(scope, vertices[0], vertices[1], vertices[2]))
            return bad;
        // The released walk tests edge zero against later edges before it moves to edge one.
        for (std::size_t j = 3; j < count; ++j) {
            if (!convert(j))
                return precision;
            if (ring_edges_meet(scope, vertices[0], vertices[1], vertices[j - 1], vertices[j]))
                return bad;
        }
        if (const auto fault = check_ring(scope, vertices, work, workspace); fault != ring_fault::none)
            return fault == ring_fault::pair_capacity ? capacity : bad;
    }
    return std::nullopt;
} catch (const scratch_limit&) {
    return capacity;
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

bool prism_has_storey(const map_effective_view& view, const prism_domain& prism) noexcept {
    if (!view.has_effective_context || !prism.storey_id)
        return false;
    const auto storey = std::ranges::find(view.building.storeys, *prism.storey_id, &space_storey::id);
    // A prism without an instance id never fits, while a storey without one fits an empty id.
    return storey != view.building.storeys.end() && storey->version == 1 && prism.instance_id &&
           storey->instance.value_or("") == *prism.instance_id;
}

prism_polygon_result prepare_prism_rings(const fp::FpScope& scope, const water_domain& domain, std::size_t byte_limit,
                                         bool cold_checks, const resource_pose* pose,
                                         membership_byte_refusal* byte_refusal) try {
    const auto count = domain.rects.size() + domain.rings.size();
    const auto vertices = prism_vertex_count(domain);
    if (cold_checks) {
        if (count > max_pieces)
            return domain_budget("WaterDomainPieces", count, max_pieces);
        if (vertices > max_vertices)
            return domain_budget("WaterDomainVertices", vertices, max_vertices);
        if (count == 0)
            return domain_failure(invalid, refusal_reason::water_domain_empty, "Domain");
    }
    if (count > max_pieces || vertices > max_vertices ||
        !reserve_membership_bytes(count, sizeof(membership_ring_storage), byte_limit, byte_refusal))
        return capacity;
    constexpr auto vertex_size = sizeof(exact_xz) + sizeof(membership_polygon_edge);
    if (!reserve_membership_bytes(vertices, vertex_size, byte_limit, byte_refusal))
        return capacity;
    std::vector<membership_ring_storage> result(count);
    ring_pair_budget pairs;
    for (std::size_t i = 0; i < count; ++i) {
        const membership_prism_piece piece{domain, i};
        if (cold_checks || pose != nullptr) {
            if (const auto* box = piece.rectangle();
                box != nullptr && (box->min_x >= box->max_x || box->min_z >= box->max_z)) {
                const auto index = static_cast<std::int32_t>(i);
                space_refusal reason{refusal_reason::bounds_invalid};
                reason.detail.field_path(indexed_path("Rects", index).view()).index(index).subject_kind("rect");
                return membership_prepare_failure{invalid, std::move(reason)};
            }
            if (piece.size() < 3)
                return domain_failure(
                    invalid, refusal_reason::value_outside_range,
                    indexed_path("Rings", static_cast<std::int32_t>(i - domain.rects.size()), ".Vertices").view());
        }
        auto& row = result[i];
        row.vertices.resize(piece.size());
        row.edges.resize(piece.size());
        for (std::size_t j = 0; j < piece.size(); ++j)
            if (frame_world(ground_frame{domain.frame}, piece.address(j, true), row.vertices[j]) != exact_status::ok)
                return precision;
        if ((cold_checks || pose != nullptr) && piece.rectangle() == nullptr) {
            ring_workspace scratch(byte_limit, byte_refusal);
            if (const auto failure = check_piece(scope, row.vertices, pairs, i - domain.rects.size(), scratch))
                return *failure;
        }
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
                    const auto status = project_membership_refusal(reason) == membership_status::capacity_exceeded
                                            ? capacity_exceeded
                                            : not_representable;
                    return membership_prepare_failure{status, std::move(reason)};
                }
                const auto* point = std::get_if<exact_xz>(&world);
                if (point == nullptr)
                    return precision;
                vertex = *point;
            }
        ring_pair_budget world_pairs;
        for (std::size_t i = 0; i < result.size(); ++i) {
            auto& row = result[i];
            ring_workspace scratch(byte_limit, byte_refusal);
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
