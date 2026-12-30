#include "tile_ground_feather.hpp"

// Its strict FP flags apply inside the mesher's scope, and the FP audit asks each such source to name it.
#include "common/fp_scope.hpp"

#include <array>
#include <cmath>
#include <cstddef>
#include <limits>
#include <span>

namespace khaoz::render::producers {
namespace {

namespace tiles = worlddata::tiles;

/// By lattice_point, in tiles.
constexpr std::array<xy, 8> lattice_plan{{{0, 0}, {1, 0}, {0, 1}, {1, 1}, {0.5F, 0}, {1, 0.5F}, {0.5F, 1}, {0, 0.5F}}};

xy plan_of(tiles::lattice_point point) noexcept { return lattice_plan[static_cast<std::size_t>(point)]; }

struct overlay_triangles {
    std::array<tiles::lattice_triangle, 4> all{};
    std::uint32_t count = 0;

    [[nodiscard]] std::span<const tiles::lattice_triangle> used() const& noexcept {
        return std::span(all).first(count);
    }
    // A loop over the span of a temporary would read it after its end.
    void used() const&& = delete;
};

/// Heights pick a full tile's inner diagonal, which cannot change what its overlay covers.
overlay_triangles triangles_of(const tiles::cell_desc& cell) noexcept {
    const tiles::cell_cut cut{cell.authored_shape, cell.raw_rotation};
    overlay_triangles result;
    result.count = tiles::triangulate(cut, tiles::split_sw_ne({0, 0, 0, 0}, cut), result.all);
    return result;
}

float cross_of(xy a, xy b) noexcept { return a.x * b.y - a.y * b.x; }

bool contains(xy p, xy a, xy b, xy c) noexcept {
    return cross_of(b - a, p - a) >= -0.00001F && cross_of(c - b, p - b) >= -0.00001F &&
           cross_of(a - c, p - c) >= -0.00001F;
}

} // namespace

overlay_boundary::overlay_boundary(const tile_ground_source& source, std::int32_t x, std::int32_t z)
    : source_(source), x_(x), z_(z), material_(source.cell(x, z).overlay) {
    // A feather is at most half a tile wide, so one ring of neighbours holds every edge that can reach this tile.
    for (std::int32_t near_z = z - 1; near_z <= z + 1; ++near_z)
        for (std::int32_t near_x = x - 1; near_x <= x + 1; ++near_x) {
            const auto& cell = source.cell(near_x, near_z);
            if (!cell.drawable || cell.overlay != material_)
                continue;
            const xy origin{static_cast<float>(near_x - x), static_cast<float>(near_z - z)};
            const auto triangles = triangles_of(cell);
            for (const auto& triangle : triangles.used()) {
                if (!triangle.overlay)
                    continue;
                const auto a = origin + plan_of(triangle.a), b = origin + plan_of(triangle.b),
                           c = origin + plan_of(triangle.c);
                add_edge(a, b, c);
                add_edge(b, c, a);
                add_edge(c, a, b);
            }
        }
}

void overlay_boundary::add_edge(xy a, xy b, xy inside) {
    // Half edges tell a neighbouring quarter cut from a covered tile edge.
    const auto middle = (a + b) * 0.5F;
    add_half(a, middle, inside);
    add_half(middle, b, inside);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The edge, then a point on its covered side.
void overlay_boundary::add_half(xy a, xy b, xy inside) {
    const auto edge = b - a;
    xy outward{-edge.y, edge.x};
    if (dot(outward, inside - a) > 0.0F)
        outward = {-outward.x, -outward.y};
    const float size = length(outward);
    const auto probe = (a + b) * 0.5F + xy{outward.x / size, outward.y / size} * 0.001F;
    if (!covered(probe))
        edges_.emplace_back(a, b);
}

bool overlay_boundary::covered(xy point) const noexcept {
    const auto dx = static_cast<std::int32_t>(std::floor(point.x));
    const auto dz = static_cast<std::int32_t>(std::floor(point.y));
    const auto& cell = source_.cell(x_ + dx, z_ + dz);
    if (!cell.drawable)
        return false;
    if (cell.overlay == 0)
        return cell.underlay == material_;
    if (cell.overlay != material_)
        return false;
    const auto local = point - xy{static_cast<float>(dx), static_cast<float>(dz)};
    const auto triangles = triangles_of(cell);
    for (const auto& triangle : triangles.used())
        if (triangle.overlay && contains(local, plan_of(triangle.a), plan_of(triangle.b), plan_of(triangle.c)))
            return true;
    return false;
}

float overlay_boundary::distance_metres(xyz position, float tile_size) const noexcept {
    // Integer offsets keep narrow widths stable far from the origin.
    const auto point =
        xy{position.x / tile_size, -position.z / tile_size} + xy{static_cast<float>(-x_), static_cast<float>(-z_)};
    float best = std::numeric_limits<float>::infinity();
    for (const auto& [a, b] : edges_) {
        const auto ab = b - a;
        const float along = unit_clamp(dot(point - a, ab) / dot(ab, ab));
        best = managed_min(best, length(point - (a + ab * along)));
    }
    return best * tile_size;
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Sizes before the slot, then the triangle in its order.
void add_feather(ground_triangles& into, const overlay_boundary& boundary, float tile_size, float width,
                 std::int32_t overlay_slot, const ground_point& a, const ground_point& b, const ground_point& c) {
    const auto centre = (a.position + b.position + c.position) / 3.0F;
    const float radius = managed_max(distance(centre, a.position),
                                     managed_max(distance(centre, b.position), distance(centre, c.position)));
    if (boundary.distance_metres(centre, tile_size) > width + radius) {
        into.add(vertex_of(a, overlay_slot), vertex_of(b, overlay_slot), vertex_of(c, overlay_slot));
        return;
    }
    int divisions = 1;
    while (divisions < 64 && static_cast<float>(divisions) * width < tile_size * 2.0F)
        divisions *= 2;
    const auto row = static_cast<std::size_t>(divisions) + 1;
    std::vector<ground_mesh_vertex> grid(row * row);
    const auto slot_plus_one =
        static_cast<float>(static_cast<std::int32_t>(static_cast<std::uint32_t>(overlay_slot) + 1U));
    for (int y = 0; y <= divisions; ++y)
        for (int x = 0; x <= divisions - y; ++x) {
            const float wb = static_cast<float>(x) / static_cast<float>(divisions);
            const float wc = static_cast<float>(y) / static_cast<float>(divisions);
            const float wa = 1.0F - wb - wc;
            const auto position = a.position * wa + b.position * wb + c.position * wc;
            float blend = unit_clamp(boundary.distance_metres(position, tile_size) / width);
            blend = blend * blend * (3.0F - 2.0F * blend);
            auto& vertex = grid[static_cast<std::size_t>(y) * row + static_cast<std::size_t>(x)];
            vertex = vertex_of(a);
            vertex.position = position;
            vertex.normal = a.normal * wa + b.normal * wb + c.normal * wc;
            for (std::size_t lane = 0; lane < 4; ++lane)
                vertex.color[lane] =
                    (a.weights[lane] * wa + b.weights[lane] * wb + c.weights[lane] * wc) * (1.0F - blend);
            vertex.tangent[2] = a.jitter * wa + b.jitter * wb + c.jitter * wc;
            vertex.tangent[3] = slot_plus_one;
        }
    for (int y = 0; y < divisions; ++y)
        for (int x = 0; x < divisions - y; ++x) {
            const auto i = static_cast<std::size_t>(y) * row + static_cast<std::size_t>(x);
            const auto next = i + row;
            into.add(grid[i], grid[i + 1], grid[next]);
            if (x + y < divisions - 1)
                into.add(grid[i + 1], grid[next + 1], grid[next]);
        }
}

} // namespace khaoz::render::producers
