#include "point_light_clusters.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <initializer_list>

namespace khaoz::render {
namespace {

constexpr uint32_t max_lights = 64;
constexpr uint32_t overflow_header = 255;
constexpr uint32_t count_bits = 8;

struct cluster_tile {
    int x;
    int y;
};

struct cluster_planes {
    std::array<point_cluster_plane, 6> planes{};
    float scale{};

    [[nodiscard]] bool build(const point_cluster_grid& grid, cluster_tile tile, int slice) noexcept;
    [[nodiscard]] bool intersects(const point_light_image& light) const noexcept;
};

bool cluster_planes::build(const point_cluster_grid& grid, cluster_tile tile, int slice) noexcept {
    const auto [x, y] = tile;
    const auto z = static_cast<std::size_t>(slice);
    const float near = grid.slice_depth[z];
    const float far = grid.slice_depth[z + 1];
    constexpr auto boundary = point_cluster_grid::boundary_index;
    const auto& ray00 = grid.rays[boundary(x, y)];
    const auto& ray10 = grid.rays[boundary(x + 1, y)];
    const auto& ray01 = grid.rays[boundary(x, y + 1)];
    const auto& ray11 = grid.rays[boundary(x + 1, y + 1)];
    const auto n00 = grid.point_at_depth(ray00, near);
    const auto n10 = grid.point_at_depth(ray10, near);
    const auto n01 = grid.point_at_depth(ray01, near);
    const auto n11 = grid.point_at_depth(ray11, near);
    const auto f00 = grid.point_at_depth(ray00, far);
    const auto f10 = grid.point_at_depth(ray10, far);
    const auto f01 = grid.point_at_depth(ray01, far);
    const auto f11 = grid.point_at_depth(ray11, far);
    const auto center = (n00 + n10 + n01 + n11 + f00 + f10 + f01 + f11) * 0.125F;
    for (const auto& corner : {n00, n10, n01, n11, f00, f10, f01, f11}) {
        const float corner_scale = max_abs(corner);
        if (!std::isfinite(corner_scale))
            return false;
        scale = std::max(scale, corner_scale);
    }

    const std::array triangles{std::array{n00, f00, f01}, std::array{n10, n11, f11}, std::array{n00, n10, f10},
                               std::array{n01, f01, f11}, std::array{n00, n01, n11}, std::array{f00, f10, f11}};
    for (std::size_t i = 0; i < triangles.size(); ++i) {
        const auto& tri = triangles[i];
        auto plane = make_point_cluster_plane(tri[0], tri[1], tri[2]);
        if (!plane)
            return false;
        if (dot(plane->normal, center) + plane->distance < 0.0F)
            plane->flip();
        planes[i] = *plane;
    }
    return true;
}

bool cluster_planes::intersects(const point_light_image& light) const noexcept {
    const auto center = xyz(std::span{light.position_radius}.first<3>());
    const auto radius = light.position_radius[3];
    const auto epsilon = point_cluster_grid::geometry_epsilon * std::max({1.0F, scale, max_abs(center), radius});
    return std::ranges::all_of(planes, [&](const auto& plane) {
        return dot(plane.normal, center) + plane.distance + radius + epsilon >= 0.0F;
    });
}

} // namespace

void point_light_clusters::build(std::span<const point_light_image> lights, const khaoz_render_frame_view& view,
                                 const khaoz_render_point_cluster_view& cluster_view) {
    diagnostics_ = {};
    diagnostics_.submitted_light_count = static_cast<uint32_t>(lights.size());
    diagnostics_.cluster_count = count;
    depth_ = point_cluster_grid::disabled_depth;
    camera_ = {};
    index_cursor_ = 0;
    used_ = 0;
    if (lights.empty())
        return;

    image_.resize(buffer_bytes / sizeof(uint32_t));
    point_cluster_grid grid;
    if (!grid.prepare(view, cluster_view)) {
        mark_invalid();
        return;
    }

    std::ranges::fill(std::span{image_}.first<count>(), 0U);
    if (!assign(grid, lights)) {
        mark_invalid();
        return;
    }

    const auto unpadded = count + index_cursor_;
    used_ = (unpadded + 3U) & ~3U;
    std::ranges::fill(std::span{image_}.subspan(unpadded, used_ - unpadded), 0U);
    depth_ = grid.depth;
    camera_ = {grid.forward[0], grid.forward[1], grid.forward[2], 0.0F};
    diagnostics_.projection =
        grid.depth[3] == 1.0F ? KHAOZ_RENDER_POINT_CLUSTER_PERSPECTIVE : KHAOZ_RENDER_POINT_CLUSTER_ORTHOGRAPHIC;
    diagnostics_.near_depth = grid.depth[0];
    diagnostics_.far_depth = grid.depth[1];
}

void point_light_clusters::mark_invalid() {
    std::ranges::fill(std::span{image_}.first<count>(), overflow_header);
    used_ = count;
    diagnostics_.overflowed_cluster_count = count;
    diagnostics_.light_reference_count = 0;
}

bool point_light_clusters::assign(const point_cluster_grid& grid, std::span<const point_light_image> lights) {
    candidates_.clear();
    const point_cluster_ranges ranges(grid);
    point_cluster_span slices;
    for (std::size_t i = 0; i < lights.size(); ++i) {
        const auto range = ranges.find(lights[i].position_radius);
        if (!range)
            continue;
        candidates_.push_back({*range, static_cast<uint32_t>(i)});
        slices.include(range->z);
    }
    for (int z = slices.first; z <= slices.last; ++z) {
        slice_candidates_.clear();
        point_cluster_span rows;
        for (std::size_t i = 0; i < candidates_.size(); ++i) {
            const auto& range = candidates_[i].range;
            if (!range.z.contains(z))
                continue;
            slice_candidates_.push_back(i);
            rows.include(range.y);
        }
        for (int y = rows.first; y <= rows.last; ++y) {
            row_candidates_.clear();
            point_cluster_span columns;
            for (const auto entry : slice_candidates_) {
                const auto& range = candidates_[entry].range;
                if (!range.y.contains(y))
                    continue;
                row_candidates_.push_back(entry);
                columns.include(range.x);
            }
            for (int x = columns.first; x <= columns.last; ++x) {
                if (!pack_cluster(grid, lights, x, y, z))
                    return false;
            }
        }
    }
    return true;
}

bool point_light_clusters::pack_cluster(const point_cluster_grid& grid, std::span<const point_light_image> lights,
                                        int x, int y, int z) {
    constexpr auto columns = point_cluster_grid::columns;
    constexpr auto rows = point_cluster_grid::rows;
    const auto cluster =
        (static_cast<std::size_t>(z) * rows + static_cast<std::size_t>(y)) * columns + static_cast<std::size_t>(x);
    const auto first = count + index_cursor_;
    cluster_planes planes;
    bool planes_built = false;
    uint32_t accepted = 0;
    for (const auto entry : row_candidates_) {
        const auto& source = candidates_[entry];
        if (!source.range.x.contains(x))
            continue;
        if (!planes_built) {
            if (!planes.build(grid, {x, y}, z))
                return false;
            planes_built = true;
        }
        if (!planes.intersects(lights[source.light]))
            continue;
        if (accepted == max_lights) {
            image_[cluster] = overflow_header;
            ++diagnostics_.overflowed_cluster_count;
            diagnostics_.light_reference_count += max_lights;
            return true;
        }
        image_[first + accepted] = source.light;
        ++accepted;
    }
    if (accepted != 0) {
        image_[cluster] = (index_cursor_ << count_bits) | accepted;
        index_cursor_ += accepted;
        diagnostics_.light_reference_count += accepted;
    }
    return true;
}

} // namespace khaoz::render
