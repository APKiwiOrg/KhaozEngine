#include "membership_prism.hpp"

#include "space_geometry.hpp"

#include <algorithm>
#include <array>

namespace khaoz::worlddata::map {
namespace {

using enum membership_prepare_status;

constexpr std::size_t max_pieces = 65'536;
constexpr std::size_t max_vertices = 262'144;
constexpr std::size_t max_pair_checks = 16'777'216;
constexpr membership_prepare_failure bad{invalid, {}};
constexpr membership_prepare_failure precision{not_representable, {}};
constexpr membership_prepare_failure capacity{capacity_exceeded, {}};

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

    lattice_address address(std::size_t vertex) const noexcept {
        if (const auto* r = rectangle())
            return {vertex == 0 || vertex == 3 ? r->min_x : r->max_x, vertex < 2 ? r->min_z : r->max_z, 1};
        return domain.rings[index - domain.rects.size()][vertex];
    }
};

std::optional<membership_prepare_failure> check_piece(const fp::FpScope& scope, prism_piece piece, std::size_t& pairs) {
    const auto count = piece.size();
    if (count < 3)
        return bad;
    if (count > max_vertices || count > (max_pair_checks - pairs) / count)
        return capacity;
    pairs += count * count;
    if (const auto* r = piece.rectangle(); r != nullptr && (r->min_x >= r->max_x || r->min_z >= r->max_z))
        return bad;
    const auto frame = ground_frame{piece.domain.frame};
    const auto point = [&](std::size_t vertex, exact_xz& out) {
        return membership_world(frame, piece.address(vertex % count), out) == exact_status::ok;
    };
    bool noncollinear = false;
    for (std::size_t i = 0; i < count; ++i) {
        exact_xz a, b, c;
        if (!point(i, a) || !point(i + 1, b) || !point(i + 2, c))
            return precision;
        if (a == b)
            return bad;
        const auto turn = exact_affine::orientation(scope, a, b, c).sign;
        if (turn == 0 && (a == c || between_points(c, a, b) || between_points(a, b, c)))
            return bad;
        noncollinear |= turn != 0;
        for (std::size_t j = i + 2; j < count; ++j) {
            if (i == 0 && j == count - 1)
                continue;
            exact_xz d, e;
            if (!point(j, d) || !point(j + 1, e))
                return precision;
            if (intersects(scope, a, b, d, e))
                return bad;
        }
    }
    return noncollinear ? std::nullopt : std::optional{bad};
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

std::optional<membership_prepare_failure> check_prism_domain(const fp::FpScope& scope, const water_domain& domain) {
    const auto pieces = domain.rects.size() + domain.rings.size();
    if (pieces == 0)
        return bad;
    if (pieces > max_pieces)
        return capacity;
    std::size_t pairs = 0;
    for (std::size_t i = 0; i < pieces; ++i)
        if (const auto failure = check_piece(scope, {domain, i}, pairs))
            return failure;
    return std::nullopt;
}

bool prism_has_storey(const map_effective_view& view, const prism_domain& prism) noexcept {
    if (!view.has_effective_context || !prism.storey_id)
        return false;
    const auto storey = std::ranges::find(view.building.storeys, *prism.storey_id, &space_storey::id);
    return storey != view.building.storeys.end() && storey->version == 1 &&
           storey->instance.value_or("") == prism.instance_id.value_or("");
}

prism_polygon_result prepare_prism_rings(const fp::FpScope& scope, const water_domain& domain, std::size_t byte_limit) {
    const auto count = domain.rects.size() + domain.rings.size();
    const auto vertices = prism_vertex_count(domain);
    if (count > max_pieces || vertices > max_vertices || count > byte_limit / sizeof(membership_ring_storage))
        return capacity;
    byte_limit -= count * sizeof(membership_ring_storage);
    constexpr auto vertex_size = sizeof(exact_xz) + sizeof(membership_polygon_edge);
    if (vertices > byte_limit / vertex_size)
        return capacity;
    byte_limit -= vertices * vertex_size;
    std::vector<membership_ring_storage> result(count);
    for (std::size_t i = 0; i < count; ++i) {
        const prism_piece piece{domain, i};
        auto& row = result[i];
        row.vertices.resize(piece.size());
        row.edges.resize(piece.size());
        for (std::size_t j = 0; j < piece.size(); ++j)
            if (frame_world(ground_frame{domain.frame}, piece.address(j), row.vertices[j]) != exact_status::ok)
                return precision;
        if (winding(scope, row.vertices) < 0)
            std::ranges::reverse(row.vertices);
        auto status =
            membership_polygon::prepare(scope, membership_polygon_kind::ring, row.vertices, row.edges, {}, row.polygon);
        if (status == exact_status::capacity) {
            if (piece.size() > byte_limit / exact_affine::storage_bytes)
                return capacity;
            const auto bytes = piece.size() * exact_affine::storage_bytes;
            row.coefficients.resize(bytes);
            byte_limit -= bytes;
            status = membership_polygon::prepare(scope, membership_polygon_kind::ring, row.vertices, row.edges,
                                                 row.coefficients, row.polygon);
        }
        if (status != exact_status::ok)
            return precision;
    }
    return result;
}

} // namespace khaoz::worlddata::map
