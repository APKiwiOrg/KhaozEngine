#include "membership_prism.hpp"

#include "space_geometry.hpp"

#include <algorithm>
#include <array>
#include <exception>
#include <memory_resource>
#include <set>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using enum membership_prepare_status;

constexpr std::size_t max_pieces = 65'536;
constexpr std::size_t max_vertices = 262'144;
constexpr std::size_t max_pair_checks = 16'777'216;
const membership_prepare_failure bad{invalid, {}};
const membership_prepare_failure precision{not_representable, {}};
const membership_prepare_failure capacity{capacity_exceeded, {}};

bool between_points(exact_xz point, exact_xz a, exact_xz b) noexcept {
    return between(point.x, a.x, b.x) && between(point.z, a.z, b.z);
}

bool intersects(const fp::FpScope& scope, exact_xz a, exact_xz b, exact_xz c, exact_xz d) noexcept {
    const auto ab_c = exact_affine::orientation(scope, a, b, c).sign;
    const auto ab_d = exact_affine::orientation(scope, a, b, d).sign;
    const auto cd_a = exact_affine::orientation(scope, c, d, a).sign;
    const auto cd_b = exact_affine::orientation(scope, c, d, b).sign;
    return (ab_c * ab_d < 0 && cd_a * cd_b < 0) || (ab_c == 0 && between_points(c, a, b)) ||
           (ab_d == 0 && between_points(d, a, b)) || (cd_a == 0 && between_points(a, c, d)) ||
           (cd_b == 0 && between_points(b, c, d));
}

struct prism_piece {
    const water_domain& domain;
    std::size_t index;

    const water_rect* rectangle() const noexcept {
        return index < domain.rects.size() ? &domain.rects[index] : nullptr;
    }

    std::size_t size() const noexcept {
        return rectangle() != nullptr ? 4 : domain.rings[index - domain.rects.size()].size();
    }

    lattice_address address(std::size_t vertex, bool world_rectangle = false) const noexcept {
        if (const auto* r = rectangle()) {
            const bool reverse = world_rectangle && domain.frame.rows == row_direction::negative_z;
            return {vertex == 0 || vertex == 3 ? r->min_x : r->max_x, (vertex < 2) != reverse ? r->min_z : r->max_z, 1};
        }
        return domain.rings[index - domain.rects.size()][vertex];
    }
};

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

membership_rect edge_box(exact_xz a, exact_xz b) noexcept {
    return {{std::min(a.x, b.x), std::min(a.z, b.z)}, {std::max(a.x, b.x), std::max(a.z, b.z)}};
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

bool bad_corner(const fp::FpScope& scope, exact_xz a, exact_xz b, exact_xz c) noexcept {
    return a == b || (exact_affine::orientation(scope, a, b, c).sign == 0 &&
                      (a == c || between_points(c, a, b) || between_points(a, b, c)));
}

class ring_stab_index {
  public:
    ring_stab_index(std::size_t points, std::pmr::memory_resource& memory) : entries_(&memory) {
        while (size_ < points)
            size_ *= 2;
    }

    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
    void update(std::size_t low, std::size_t high, std::size_t item, bool add) {
        for (auto l = low + size_, r = high + size_ + 1; l < r; l /= 2, r /= 2) {
            if (l % 2 != 0)
                touch(l++, item, add);
            if (r % 2 != 0)
                touch(--r, item, add);
        }
    }

    template <typename Visit> bool at(std::size_t point, Visit visit) const {
        for (auto node = point + size_; node != 0; node /= 2)
            for (auto it = entries_.lower_bound({node, 0}); it != entries_.end() && it->first == node; ++it)
                if (!visit(it->second))
                    return false;
        return true;
    }

  private:
    void touch(std::size_t node, std::size_t item, bool add) {
        if (add)
            entries_.emplace(node, item);
        else
            entries_.erase({node, item});
    }

    std::size_t size_ = 1;
    std::pmr::set<std::pair<std::size_t, std::size_t>> entries_;
};

std::optional<membership_prepare_failure> cold_ring(const fp::FpScope& scope, std::span<const exact_xz> ring,
                                                    std::size_t& pairs, std::size_t part,
                                                    std::pmr::memory_resource& memory) {
    const auto count = ring.size();
    const auto field = indexed_path("Rings", static_cast<std::int32_t>(part));
    const auto faulty = [&](refusal_reason reason) {
        auto answer = domain_failure(invalid, reason, field.view());
        answer.reason->detail.index(static_cast<std::int32_t>(part)).subject_kind("ring");
        return answer;
    };
    const auto first = std::ranges::find_if(ring, [&](exact_xz point) { return point != ring.front(); });
    if (first == ring.end() || std::ranges::none_of(ring, [&](exact_xz p) {
            return exact_affine::orientation(scope, ring.front(), *first, p).sign != 0;
        }))
        return faulty(refusal_reason::water_domain_zero_area);
    for (std::size_t i = 0; i < count; ++i) {
        const auto a = ring[i == 0 ? count - 1 : i - 1], b = ring[i], c = ring[(i + 1) % count];
        if (bad_corner(scope, a, b, c))
            return faulty(refusal_reason::water_domain_self_intersects);
    }
    if (count == 3)
        return std::nullopt;
    if (count == 4) {
        for (std::size_t i = 0; i < 2; ++i)
            if (intersects(scope, ring[i], ring[i + 1], ring[i + 2], ring[(i + 3) % 4]))
                return faulty(refusal_reason::water_domain_self_intersects);
        return std::nullopt;
    }
    std::pmr::vector<membership_rect> boxes(count, &memory);
    std::pmr::vector<exact_value> zs(&memory);
    zs.reserve(2 * count);
    std::pmr::vector<std::size_t> enter(count, &memory), exit(count, &memory);
    for (std::size_t i = 0; i < count; ++i) {
        boxes[i] = edge_box(ring[i], ring[(i + 1) % count]);
        zs.push_back(boxes[i].minimum.z);
        zs.push_back(boxes[i].maximum.z);
        enter[i] = exit[i] = i;
    }
    std::ranges::sort(zs);
    zs.erase(std::unique(zs.begin(), zs.end()), zs.end());
    std::ranges::sort(
        enter, [&](auto a, auto b) { return std::pair{boxes[a].minimum.x, a} < std::pair{boxes[b].minimum.x, b}; });
    std::ranges::sort(
        exit, [&](auto a, auto b) { return std::pair{boxes[a].maximum.x, a} < std::pair{boxes[b].maximum.x, b}; });
    std::pmr::vector<std::pair<std::size_t, std::size_t>> limits(count, &memory);
    for (std::size_t i = 0; i < count; ++i) {
        const auto lo = std::ranges::lower_bound(zs, boxes[i].minimum.z);
        const auto hi = std::ranges::lower_bound(zs, boxes[i].maximum.z);
        limits[i] = {static_cast<std::size_t>(lo - zs.begin()), static_cast<std::size_t>(hi - zs.begin())};
    }

    ring_stab_index index(zs.size(), memory);
    std::pmr::set<std::pair<std::size_t, std::size_t>> by_low(&memory);
    std::optional<membership_prepare_failure> result;
    std::size_t retired = 0;
    for (const auto current : enter) {
        while (retired < count && boxes[exit[retired]].maximum.x < boxes[current].minimum.x) {
            const auto exited = exit[retired++];
            const auto [low, high] = limits[exited];
            by_low.erase({low, exited});
            index.update(low, high, exited, false);
        }
        const auto [low, high] = limits[current];
        const auto inspect = [&](std::size_t other, bool from_stab) {
            if (++pairs > max_pair_checks) {
                result = domain_budget("WaterDomainPairChecks", pairs, max_pair_checks);
                return false;
            }
            const auto gap = current > other ? current - other : other - current;
            if ((!from_stab || limits[other].first < low) && gap != 1 && gap != count - 1 &&
                boxes[current].touches(boxes[other]) &&
                intersects(scope, ring[current], ring[(current + 1) % count], ring[other], ring[(other + 1) % count])) {
                result = faulty(refusal_reason::water_domain_self_intersects);
                return false;
            }
            return true;
        };
        for (auto it = by_low.lower_bound({low, 0}); it != by_low.end() && it->first <= high; ++it)
            if (!inspect(it->second, false))
                return result;
        if (!index.at(low, [&](std::size_t other) { return inspect(other, true); }))
            return result;
        by_low.emplace(low, current);
        index.update(low, high, current, true);
    }
    return std::nullopt;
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
    std::size_t pairs = 0, work = 0;
    std::array<exact_xz, 4> few{};
    std::pmr::vector<exact_xz> many(&workspace);
    for (std::size_t i = 0; i < pieces; ++i) {
        const prism_piece piece{domain, i};
        const auto count = piece.size();
        if (count < 3)
            return bad;
        if (count > max_vertices || count > (max_pair_checks - pairs) / count)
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
        if (bad_corner(scope, vertices[0], vertices[1], vertices[2]))
            return bad;
        // The released walk tests edge zero against later edges before it moves to edge one.
        for (std::size_t j = 3; j < count; ++j) {
            if (!convert(j))
                return precision;
            if (intersects(scope, vertices[0], vertices[1], vertices[j - 1], vertices[j]))
                return bad;
        }
        if (auto failure = cold_ring(scope, vertices, work, i, workspace)) {
            if (allocation_failed(failure->reason))
                return failure;
            return failure->status == capacity_exceeded ? capacity : bad;
        }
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
    std::size_t pairs = 0;
    for (std::size_t i = 0; i < count; ++i) {
        const prism_piece piece{domain, i};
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
            if (const auto failure = cold_ring(scope, row.vertices, pairs, i - domain.rects.size(), scratch))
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
        std::size_t world_pairs = 0;
        for (std::size_t i = 0; i < result.size(); ++i) {
            auto& row = result[i];
            ring_workspace scratch(byte_limit, byte_refusal);
            if (const auto failure = cold_ring(scope, row.vertices, world_pairs, i, scratch))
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
