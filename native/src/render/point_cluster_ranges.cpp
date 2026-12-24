#include "point_cluster_ranges.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <span>

namespace khaoz::render {
namespace {

constexpr auto columns = point_cluster_grid::columns;
constexpr auto rows = point_cluster_grid::rows;

bool boundary_plane(const point_cluster_grid& grid, std::size_t first, std::size_t last, std::size_t beside,
                    bool beside_is_positive, point_cluster_plane& output) noexcept {
    auto plane =
        make_point_cluster_plane(grid.rays[first].clip_near, grid.rays[first].clip_far, grid.rays[last].clip_far);
    if (!plane)
        return false;
    const float side = dot(plane->normal, grid.rays[beside].clip_far) + plane->distance;
    if (!std::isfinite(side) || side == 0.0F)
        return false;
    if ((side < 0.0F) == beside_is_positive)
        plane->flip();
    output = *plane;
    return true;
}

std::optional<point_cluster_span> tile_span(std::span<const point_cluster_plane> boundaries, frame_vec3 center,
                                            float reach) noexcept {
    const int last = static_cast<int>(boundaries.size()) - 2;
    point_cluster_span span;
    float lower = boundaries.front().dot_coordinate(center);
    for (int tile = 0; tile <= last; ++tile) {
        const float upper = boundaries[static_cast<std::size_t>(tile) + 1].dot_coordinate(center);
        if (!std::isfinite(lower) || !std::isfinite(upper))
            return point_cluster_span{0, last};
        if (lower >= -reach && upper <= reach)
            span.include({tile, tile});
        lower = upper;
    }
    if (span.last < 0)
        return std::nullopt;
    return span;
}

} // namespace

std::optional<point_cluster_span> reached_slices(const point_cluster_grid& grid, point_cluster_depths depths) noexcept {
    const auto& splits = grid.slice_depth;
    if (depths.far < splits.front() || depths.near > splits.back())
        return std::nullopt;
    auto reached = all_point_clusters.z;
    while (reached.first < reached.last && splits[static_cast<std::size_t>(reached.first) + 1] < depths.near)
        ++reached.first;
    while (reached.last > reached.first && splits[static_cast<std::size_t>(reached.last)] > depths.far)
        --reached.last;
    return reached;
}

float point_cluster_plane::dot_coordinate(frame_vec3 p) const noexcept {
    // Plane.DotCoordinate uses a four-lane dot. The exact cluster test adds distance after a three-lane dot.
    return (normal[0] * p[0] + normal[1] * p[1]) + (normal[2] * p[2] + distance);
}

void point_cluster_plane::flip() noexcept {
    normal = {-normal[0], -normal[1], -normal[2]};
    distance = -distance;
}

std::optional<point_cluster_plane> make_point_cluster_plane(frame_vec3 a, frame_vec3 b, frame_vec3 c) noexcept {
    auto normal = cross(b - a, c - a);
    const float length_squared = dot(normal, normal);
    if (!std::isfinite(length_squared) || length_squared <= 1e-16F)
        return std::nullopt;
    normal = normal / std::sqrt(length_squared);
    const float distance = -dot(normal, a);
    if (!std::isfinite(distance))
        return std::nullopt;
    return point_cluster_plane{normal, distance};
}

point_cluster_ranges::point_cluster_ranges(const point_cluster_grid& grid) noexcept
    : grid_(grid), tiles_valid_(prepare_tiles()) {}

bool point_cluster_ranges::prepare_tiles() noexcept {
    constexpr auto boundary = point_cluster_grid::boundary_index;
    for (int x = 0; x <= columns; ++x) {
        if (!boundary_plane(grid_, boundary(x, 0), boundary(x, rows), boundary(x < columns ? x + 1 : x - 1, 0),
                            x < columns, columns_[static_cast<std::size_t>(x)]))
            return false;
    }
    for (int y = 0; y <= rows; ++y) {
        if (!boundary_plane(grid_, boundary(0, y), boundary(columns, y), boundary(0, y < rows ? y + 1 : y - 1),
                            y < rows, rows_[static_cast<std::size_t>(y)]))
            return false;
    }
    return true;
}

std::optional<point_cluster_range> point_cluster_ranges::find(const frame_vec4& position_radius) const noexcept {
    const auto center = xyz(std::span{position_radius}.first<3>());
    const float radius = position_radius[3];
    if (!std::ranges::all_of(position_radius, [](float lane) { return std::isfinite(lane); }) || radius < 0.0F)
        return std::nullopt;

    constexpr float margin_scale = 1e-3F;
    const float scale = std::max({grid_.geometry_scale, 1.0F, max_abs(center), radius});
    const float reach = radius + margin_scale * scale;
    const float depth = dot(center - grid_.eye, grid_.forward);
    const float near = depth - reach;
    const float far = depth + reach;
    if (!std::isfinite(near) || !std::isfinite(far))
        return all_point_clusters;

    const auto z = reached_slices(grid_, {near, far});
    if (!z)
        return std::nullopt;

    if (near <= grid_.slice_depth.front() || !tiles_valid_)
        return point_cluster_range{all_point_clusters.x, all_point_clusters.y, *z};
    const auto x = tile_span(columns_, center, reach);
    if (!x)
        return std::nullopt;
    const auto y = tile_span(rows_, center, reach);
    if (!y)
        return std::nullopt;
    return point_cluster_range{*x, *y, *z};
}

} // namespace khaoz::render
