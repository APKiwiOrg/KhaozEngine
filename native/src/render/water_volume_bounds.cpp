#include "water_volume_bounds.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <limits>
#include <span>

namespace khaoz::render {
namespace {

constexpr float epsilon_scale = point_cluster_grid::geometry_epsilon;
constexpr std::size_t near_face = 4;
constexpr std::size_t far_face = 5;

bool finite(const frame_vec3& value) noexcept {
    return std::ranges::all_of(value, [](float lane) { return std::isfinite(lane); });
}

frame_vec3 minimum(const frame_vec3& a, const frame_vec3& b) noexcept {
    return {managed_min(a[0], b[0]), managed_min(a[1], b[1]), managed_min(a[2], b[2])};
}

frame_vec3 maximum(const frame_vec3& a, const frame_vec3& b) noexcept {
    return {managed_max(a[0], b[0]), managed_max(a[1], b[1]), managed_max(a[2], b[2])};
}

float depth_scale(const point_cluster_grid& grid) noexcept {
    return managed_max(std::abs(grid.depth[0]), std::abs(grid.depth[1]));
}

std::optional<point_cluster_plane> facing_plane(const std::array<frame_vec3, 3>& corners,
                                                const frame_vec3& inside) noexcept {
    auto plane = make_point_cluster_plane(corners[0], corners[1], corners[2]);
    if (!plane)
        return std::nullopt;
    const float side = dot(plane->normal, inside) + plane->distance;
    if (!std::isfinite(side))
        return std::nullopt;
    if (side < 0.0F)
        plane->flip();
    return plane;
}

struct tile_boundary {
    std::size_t first;
    std::size_t last;
    std::size_t beside;
    bool beside_is_positive;
};

bool boundary_plane(const point_cluster_grid& grid, const tile_boundary& at, point_cluster_plane& output) noexcept {
    const auto& beside = grid.rays[at.beside].clip_far;
    auto plane = facing_plane(
        {grid.rays[at.first].clip_near, grid.rays[at.first].clip_far, grid.rays[at.last].clip_far}, beside);
    if (!plane || plane->dot_coordinate(beside) == 0.0F)
        return false;
    if (!at.beside_is_positive)
        plane->flip();
    output = *plane;
    return true;
}

struct distance_interval {
    float low{std::numeric_limits<float>::infinity()};
    float high{-std::numeric_limits<float>::infinity()};

    [[nodiscard]] bool include(float distance) noexcept {
        low = std::min(low, distance);
        high = std::max(high, distance);
        return std::isfinite(distance);
    }
};

std::optional<point_cluster_span> tile_span(std::span<const point_cluster_plane> boundaries,
                                            const std::array<frame_vec3, 8>& corners, float margin) noexcept {
    const point_cluster_span every{0, static_cast<int>(boundaries.size()) - 2};
    point_cluster_span span;
    distance_interval lower;
    for (std::size_t boundary = 0; boundary < boundaries.size(); ++boundary) {
        distance_interval upper;
        for (const auto& corner : corners) {
            if (!upper.include(boundaries[boundary].dot_coordinate(corner)))
                return every;
        }
        if (boundary != 0 && !(lower.high < -margin || upper.low > margin)) {
            const int tile = static_cast<int>(boundary) - 1;
            span.include({tile, tile});
        }
        lower = upper;
    }
    if (span.last < 0)
        return std::nullopt;
    return span;
}

} // namespace

std::array<frame_vec3, 8> water_volume_box::corners() const noexcept {
    std::array<frame_vec3, 8> result{};
    for (std::size_t corner = 0; corner < result.size(); ++corner)
        for (std::size_t axis = 0; axis < low.size(); ++axis)
            result[corner][axis] = ((corner >> axis) & 1U) == 0 ? low[axis] : high[axis];
    return result;
}

water_volume_ranges::water_volume_ranges(const point_cluster_grid& grid) noexcept
    : grid_(grid), tiles_valid_(prepare_tiles()) {
    constexpr float margin_scale = 1e-3F;
    const float scale = managed_max(1.0F, managed_max(grid.geometry_scale, depth_scale(grid)));
    margin_ = margin_scale * scale;
    limit_ = managed_min(std::numeric_limits<float>::max(), scale + margin_);
}

bool water_volume_ranges::prepare_tiles() noexcept {
    constexpr auto boundary = point_cluster_grid::boundary_index;
    constexpr auto columns = point_cluster_grid::columns;
    constexpr auto rows = point_cluster_grid::rows;
    for (int x = 0; x <= columns; ++x) {
        const bool inner = x < columns;
        if (!boundary_plane(grid_, {boundary(x, 0), boundary(x, rows), boundary(inner ? x + 1 : x - 1, 0), inner},
                            columns_[static_cast<std::size_t>(x)]))
            return false;
    }
    for (int y = 0; y <= rows; ++y) {
        const bool inner = y < rows;
        if (!boundary_plane(grid_, {boundary(0, y), boundary(columns, y), boundary(0, inner ? y + 1 : y - 1), inner},
                            rows_[static_cast<std::size_t>(y)]))
            return false;
    }
    return true;
}

std::optional<water_volume_box> water_volume_ranges::clip(const water_volume_record& record) const noexcept {
    const water_volume_box box{
        maximum({record.min_x, record.floor_y, record.min_z}, {-limit_, -limit_, -limit_}),
        minimum({record.max_x, record.surface_y, record.max_z}, {limit_, limit_, limit_}),
    };
    if (!finite(box.low) || !finite(box.high) || box.low[0] > box.high[0] || box.low[1] > box.high[1] ||
        box.low[2] > box.high[2])
        return std::nullopt;
    return box;
}

std::optional<point_cluster_range> water_volume_ranges::find(const water_volume_box& box) const noexcept {
    const auto corners = box.corners();
    distance_interval depth;
    for (const auto& corner : corners) {
        if (!depth.include(dot(corner - grid_.eye, grid_.forward)))
            return all_point_clusters;
    }
    depth.low -= margin_;
    depth.high += margin_;
    if (!std::isfinite(depth.low) || !std::isfinite(depth.high))
        return all_point_clusters;
    const auto z = reached_slices(grid_, {depth.low, depth.high});
    if (!z)
        return std::nullopt;

    if (depth.low <= grid_.slice_depth.front() || !tiles_valid_)
        return point_cluster_range{all_point_clusters.x, all_point_clusters.y, *z};
    const auto x = tile_span(columns_, corners, margin_);
    if (!x)
        return std::nullopt;
    const auto y = tile_span(rows_, corners, margin_);
    if (!y)
        return std::nullopt;
    return point_cluster_range{*x, *y, *z};
}

water_volume_cell::water_volume_cell(const point_cluster_grid& grid, point_cluster_cell cell) noexcept
    : depth_epsilon_(epsilon_scale * managed_max(1.0F, depth_scale(grid))), slice_(cell.z), sound_(build(grid, cell)) {}

bool water_volume_cell::build(const point_cluster_grid& grid, point_cluster_cell cell) noexcept {
    const auto corners = grid.corners(cell);
    bounds_ = {corners.points[0], corners.points[0]};
    for (const auto& corner : std::span{corners.points}.subspan<1>()) {
        bounds_.low = minimum(bounds_.low, corner);
        bounds_.high = maximum(bounds_.high, corner);
    }
    const float near = grid.slice_depth[static_cast<std::size_t>(cell.z)];
    const float far = grid.slice_depth[static_cast<std::size_t>(cell.z) + 1];
    scale_ = managed_max(1.0F, managed_max(managed_max(max_abs(bounds_.low), max_abs(bounds_.high)),
                                           managed_max(std::abs(near), std::abs(far))));

    // A fragment just outside the depth range is clamped into the end slices, along its own tile ray.
    if ((cell.z == 0 && !widen(grid, cell, near - depth_epsilon_)) ||
        (cell.z == point_cluster_grid::slices - 1 && !widen(grid, cell, far + depth_epsilon_)))
        return false;
    if (!finite(bounds_.low) || !finite(bounds_.high) || !std::isfinite(scale_))
        return false;
    bounds_epsilon_ = epsilon_scale * managed_max(scale_, managed_max(max_abs(bounds_.low), max_abs(bounds_.high)));

    const auto center = corners.center();
    const auto triangles = corners.faces();
    for (std::size_t face = 0; face < triangles.size(); ++face) {
        const auto plane = facing_plane(triangles[face], center);
        if (!plane)
            return false;
        faces_[face] = *plane;
    }
    return true;
}

bool water_volume_cell::widen(const point_cluster_grid& grid, point_cluster_cell cell, float depth) noexcept {
    for (int y = cell.y; y <= cell.y + 1; ++y)
        for (int x = cell.x; x <= cell.x + 1; ++x) {
            const auto point = grid.point_at_depth(grid.rays[point_cluster_grid::boundary_index(x, y)], depth);
            if (!finite(point))
                return false;
            bounds_.low = minimum(bounds_.low, point);
            bounds_.high = maximum(bounds_.high, point);
        }
    return true;
}

bool water_volume_cell::overlaps(const water_volume_box& box) const noexcept {
    for (std::size_t axis = 0; axis < box.low.size(); ++axis) {
        if (!(box.low[axis] <= bounds_.high[axis] + bounds_epsilon_ &&
              box.high[axis] >= bounds_.low[axis] - bounds_epsilon_))
            return false;
    }
    return true;
}

bool water_volume_cell::reaches(const water_volume_box& box) const noexcept {
    if (!sound_)
        return true;
    // The faces alone accept a tall box by a different corner for each of them.
    if (!overlaps(box))
        return false;
    for (std::size_t face = 0; face < faces_.size(); ++face) {
        const auto& plane = faces_[face];
        frame_vec3 support{};
        for (std::size_t axis = 0; axis < support.size(); ++axis)
            support[axis] = plane.normal[axis] >= 0.0F ? box.high[axis] : box.low[axis];
        const float distance = plane.dot_coordinate(support);
        const float magnitude = std::abs(plane.normal[0] * support[0]) + std::abs(plane.normal[1] * support[1]) +
                                std::abs(plane.normal[2] * support[2]) + std::abs(plane.distance);
        float epsilon = epsilon_scale * managed_max(scale_, magnitude);
        if ((face == near_face && slice_ == 0) || (face == far_face && slice_ == point_cluster_grid::slices - 1))
            epsilon = managed_max(epsilon, depth_epsilon_);
        if (std::isfinite(distance) && distance < -epsilon)
            return false;
    }
    return true;
}

} // namespace khaoz::render
