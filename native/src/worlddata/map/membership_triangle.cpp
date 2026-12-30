#include "membership_triangle.hpp"

#include "membership_polygon.hpp"
#include "space_geometry.hpp"

namespace khaoz::worlddata::map {

exact_status membership_triangle::prepare(const fp::FpScope& scope, const std::array<exact_point, 3>& points,
                                          std::span<std::byte> coefficients, membership_triangle& out) noexcept {
    membership_triangle triangle;
    const std::array vertices{horizontal(points[0]), horizontal(points[1]), horizontal(points[2])};
    triangle.orientation_ = exact_affine::orientation(scope, vertices[0], vertices[1], vertices[2]).sign;
    if (triangle.orientation_ == 0)
        return exact_status::zero_denominator;
    const auto with_storage = [&coefficients](auto build, exact_affine& affine) {
        auto status = build(std::span<std::byte>{}, affine);
        if (status == exact_status::capacity && !coefficients.empty()) {
            status = build(coefficients, affine);
            coefficients = coefficients.subspan(affine.stored_bytes());
        }
        return status;
    };
    for (std::size_t i = 0; i < vertices.size(); ++i) {
        const auto from = vertices[i], to = vertices[(i + 1) % vertices.size()];
        const auto status = with_storage(
            [&](std::span<std::byte> bytes, exact_affine& edge) { return exact_affine::edge(from, to, bytes, edge); },
            triangle.edges_[i]);
        if (status != exact_status::ok)
            return status;
        if (triangle.orientation_ < 0 ? membership_owns_edge(to, from) : membership_owns_edge(from, to))
            triangle.owned_edges_ |= 1U << i;
    }
    const auto status = with_storage(
        [&](std::span<std::byte> bytes, exact_affine& plane) { return exact_affine::plane(points, bytes, plane); },
        triangle.height_);
    if (status == exact_status::ok)
        out = triangle;
    return status;
}

std::size_t membership_triangle::stored_bytes() const noexcept {
    auto bytes = height_.stored_bytes();
    for (const auto& edge : edges_)
        bytes += edge.stored_bytes();
    return bytes;
}

bool membership_triangle::contains(const fp::FpScope& scope, exact_xz point, bool half_open) const noexcept {
    for (std::size_t i = 0; i < edges_.size(); ++i) {
        const auto side = edges_[i].side(scope, point);
        if (side * orientation_ < 0 || (side == 0 && half_open && (owned_edges_ & (1U << i)) == 0))
            return false;
    }
    return orientation_ != 0;
}

exact_status membership_triangle::height(const fp::FpScope& scope, exact_xz point,
                                         std::optional<exact_value>& out) const noexcept {
    out.reset();
    if (!contains(scope, point))
        return exact_status::ok;
    exact_value height;
    const auto status = height_.try_value(point, height);
    if (status == exact_status::ok)
        out = height;
    return status;
}

exact_status membership_height(const fp::FpScope& scope, std::span<const membership_triangle> triangles, exact_xz point,
                               std::optional<exact_value>& out) noexcept {
    out.reset();
    for (const auto& triangle : triangles) {
        const auto status = triangle.height(scope, point, out);
        if (status != exact_status::ok || out)
            return status;
    }
    return exact_status::ok;
}

int membership_direction(const fp::FpScope& scope, std::span<const membership_triangle> triangles,
                         exact_xz point) noexcept {
    const membership_triangle* first = nullptr;
    for (const auto& triangle : triangles) {
        if (!triangle.contains(scope, point))
            continue;
        if (triangle.contains(scope, point, true))
            return triangle.direction();
        if (first == nullptr)
            first = &triangle;
    }
    return first == nullptr ? 0 : first->direction();
}

} // namespace khaoz::worlddata::map
