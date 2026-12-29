#pragma once

#include "refusal.hpp"

#include <array>
#include <optional>
#include <span>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {

enum class lattice_point : std::uint8_t { sw, se, nw, ne, mid_s, mid_e, mid_n, mid_w };
enum class cell_edge : std::uint8_t { south, east, north, west };

struct lattice_triangle {
    lattice_point a;
    lattice_point b;
    lattice_point c;
    bool overlay;
};

/// A lattice point in half cells from the south west corner.
struct half_cell {
    std::int32_t x;
    std::int32_t z;
};

inline constexpr std::size_t max_cell_triangles = 4;
inline constexpr std::size_t max_parent_children = 192;
using cell_triangles = std::array<lattice_triangle, max_cell_triangles>;
/// Segments of the four edges of one cell, zero for an edge that is not divided.
using edge_segments = std::span<const std::uint8_t, 4>;

[[nodiscard]] constexpr half_cell local_twice(lattice_point point) noexcept {
    constexpr std::array<half_cell, 8> table{{{0, 0}, {2, 0}, {0, 2}, {2, 2}, {1, 0}, {2, 1}, {1, 2}, {0, 1}}};
    return table[static_cast<std::size_t>(point)];
}

/// The two corners a point lies between, the same one twice for a corner.
[[nodiscard]] constexpr std::pair<lattice_point, lattice_point> ends(lattice_point point) noexcept {
    using enum lattice_point;
    switch (point) {
    case mid_s:
        return {sw, se};
    case mid_e:
        return {se, ne};
    case mid_n:
        return {nw, ne};
    case mid_w:
        return {sw, nw};
    default:
        return {point, point};
    }
}

struct cell_corners {
    std::int32_t sw;
    std::int32_t se;
    std::int32_t nw;
    std::int32_t ne;
};

struct cell_shape {
    std::uint8_t cut;
    std::uint8_t rotation;
    std::uint8_t topology;
};

/// Whether the diagonal runs from the south west to the north east corner.
[[nodiscard]] std::variant<bool, refusal> split_sw_ne(cell_corners heights, cell_shape shape) noexcept;
/// Writes two or four counter clockwise triangles in lattice XZ and returns their number.
std::size_t triangulate(std::uint8_t cut, std::uint8_t rotation, bool split, cell_triangles& into) noexcept;

struct edge_run {
    cell_edge edge;
    std::int32_t start;
    std::int32_t end;
};

/// The cell edge a parent side runs along, with its ends in half cells.
[[nodiscard]] std::optional<edge_run> edge_of(lattice_point from, lattice_point to) noexcept;
[[nodiscard]] constexpr bool between(std::int32_t step, std::int32_t segments, edge_run run) noexcept {
    const auto low = run.start < run.end ? run.start : run.end;
    const auto high = run.start < run.end ? run.end : run.start;
    return 2 * step > low * segments && 2 * step < high * segments;
}
[[nodiscard]] std::size_t count_children(const lattice_triangle& parent, edge_segments segments) noexcept;

} // namespace khaoz::worlddata::map
