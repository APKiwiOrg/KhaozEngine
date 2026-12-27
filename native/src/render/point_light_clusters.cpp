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

struct cluster_planes {
    std::array<point_cluster_plane, 6> planes{};
    float scale{};

    [[nodiscard]] bool build(const point_cluster_corners& corners) noexcept;
    [[nodiscard]] bool intersects(const point_light_image& light) const noexcept;
};

bool cluster_planes::build(const point_cluster_corners& corners) noexcept {
    for (const auto& corner : corners.points) {
        const float corner_scale = max_abs(corner);
        if (!std::isfinite(corner_scale))
            return false;
        scale = std::max(scale, corner_scale);
    }

    const auto center = corners.center();
    const auto faces = corners.faces();
    for (std::size_t i = 0; i < faces.size(); ++i) {
        auto plane = make_point_cluster_plane(faces[i][0], faces[i][1], faces[i][2]);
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

void point_light_clusters::build(std::span<const point_light_image> lights, const point_cluster_grid* grid) {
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
    if (grid == nullptr) {
        mark_invalid();
        return;
    }

    std::ranges::fill(std::span{image_}.first<count>(), 0U);
    if (!assign(*grid, lights)) {
        mark_invalid();
        return;
    }

    const auto unpadded = count + index_cursor_;
    used_ = (unpadded + 3U) & ~3U;
    std::ranges::fill(std::span{image_}.subspan(unpadded, used_ - unpadded), 0U);
    depth_ = grid->depth;
    camera_ = {grid->forward[0], grid->forward[1], grid->forward[2], 0.0F};
    diagnostics_.projection =
        grid->depth[3] == 1.0F ? KHAOZ_RENDER_POINT_CLUSTER_PERSPECTIVE : KHAOZ_RENDER_POINT_CLUSTER_ORTHOGRAPHIC;
    diagnostics_.near_depth = grid->depth[0];
    diagnostics_.far_depth = grid->depth[1];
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
    for (std::size_t i = 0; i < lights.size(); ++i) {
        if (const auto range = ranges.find(lights[i].position_radius))
            candidates_.push_back({*range, static_cast<uint32_t>(i)});
    }
    return sweep_.run(
        std::span<const candidate>{candidates_},
        [&](point_cluster_cell cell, std::span<const uint32_t> row) { return pack_cluster(grid, lights, cell, row); });
}

bool point_light_clusters::pack_cluster(const point_cluster_grid& grid, std::span<const point_light_image> lights,
                                        point_cluster_cell cell, std::span<const uint32_t> row) {
    const auto cluster = point_cluster_grid::cluster_index(cell);
    const auto first = count + index_cursor_;
    cluster_planes planes;
    bool planes_built = false;
    uint32_t accepted = 0;
    for (const auto entry : row) {
        const auto& source = candidates_[entry];
        if (!source.range.x.contains(cell.x))
            continue;
        if (!planes_built) {
            if (!planes.build(grid.corners(cell)))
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
