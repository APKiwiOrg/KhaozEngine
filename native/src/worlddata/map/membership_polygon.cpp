#include "membership_polygon.hpp"

#include "space_geometry.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {

bool membership_owns_edge(exact_xz from, exact_xz to) noexcept {
    return to.z < from.z || (to.z == from.z && from.x < to.x);
}

exact_status membership_polygon::prepare(const fp::FpScope& scope, membership_polygon_kind kind,
                                         std::span<const exact_xz> vertices, std::span<membership_polygon_edge> edges,
                                         std::span<std::byte> coefficients, membership_polygon& out) noexcept {
    if (vertices.size() < 3 || (kind == membership_polygon_kind::cell && vertices.size() != 4))
        return exact_status::invalid_denominator;
    if (edges.size() < vertices.size())
        return exact_status::capacity;
    membership_rect bounds{vertices.front(), vertices.front()};
    for (std::size_t i = 0; i < vertices.size(); ++i) {
        const auto point = vertices[i], next = vertices[(i + 1) % vertices.size()];
        auto& edge = edges[i];
        auto status = exact_affine::edge(point, next, {}, edge.equation);
        if (status == exact_status::capacity && coefficients.size() >= exact_affine::storage_bytes) {
            status = exact_affine::edge(point, next, coefficients.first(exact_affine::storage_bytes), edge.equation);
            coefficients = coefficients.subspan(exact_affine::storage_bytes);
        }
        if (status != exact_status::ok)
            return status;

        edge.owns = membership_owns_edge(point, next);
        const auto previous = vertices[i == 0 ? vertices.size() - 1 : i - 1];
        edge.turn = static_cast<std::int8_t>(exact_affine::orientation(scope, previous, point, next).sign);
        bounds.minimum.x = std::min(bounds.minimum.x, point.x);
        bounds.minimum.z = std::min(bounds.minimum.z, point.z);
        bounds.maximum.x = std::max(bounds.maximum.x, point.x);
        bounds.maximum.z = std::max(bounds.maximum.z, point.z);
    }
    out.bounds_ = bounds;
    out.vertices_ = vertices;
    out.edges_ = edges.first(vertices.size());
    out.kind_ = kind;
    return exact_status::ok;
}

bool membership_polygon::contains(const fp::FpScope& scope, exact_xz point) const noexcept {
    if (!bounds_.contains(point))
        return false;
    return kind_ == membership_polygon_kind::cell ? contains_cell(scope, point) : contains_ring(scope, point);
}

bool membership_polygon::contains_cell(const fp::FpScope& scope, exact_xz point) const noexcept {
    int direction = 0;
    for (std::size_t i = 0; i < edges_.size(); ++i) {
        const auto side = edges_[i].equation.sign(scope, point).sign;
        if (side == 0) {
            if (i == 1 || i == 2)
                return false;
            continue;
        }
        if (direction != 0 && direction != side)
            return false;
        direction = side;
    }
    return direction != 0;
}

bool membership_polygon::contains_ring(const fp::FpScope& scope, exact_xz point) const noexcept {
    int winding = 0;
    for (std::size_t i = 0; i < vertices_.size(); ++i) {
        const auto a = vertices_[i], b = vertices_[(i + 1) % vertices_.size()];
        const auto& edge = edges_[i];
        if (point == a) {
            const auto previous = edges_[i == 0 ? edges_.size() - 1 : i - 1].owns;
            if (edge.turn > 0)
                return previous && edge.owns;
            if (edge.turn < 0)
                return previous || edge.owns;
            return edge.owns;
        }
        const auto side = edge.equation.sign(scope, point).sign;
        if (side == 0 && point != b && between(point.x, a.x, b.x) && between(point.z, a.z, b.z))
            return edge.owns;
        if (a.z <= point.z && b.z > point.z && side > 0)
            ++winding;
        else if (a.z > point.z && b.z <= point.z && side < 0)
            --winding;
    }
    return winding != 0;
}

} // namespace khaoz::worlddata::map
