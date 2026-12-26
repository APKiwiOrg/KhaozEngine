#pragma once

#include "point_cluster_grid.hpp"

#include <array>
#include <cstddef>
#include <optional>

namespace khaoz::render {

struct point_cluster_span {
    int first{};
    int last{-1};

    [[nodiscard]] constexpr bool contains(int index) const noexcept { return first <= index && index <= last; }
    constexpr void include(point_cluster_span span) noexcept {
        if (last < first) {
            *this = span;
            return;
        }
        first = span.first < first ? span.first : first;
        last = span.last > last ? span.last : last;
    }
};

struct point_cluster_range {
    point_cluster_span x;
    point_cluster_span y;
    point_cluster_span z;
};

inline constexpr point_cluster_range all_point_clusters{
    {0, point_cluster_grid::columns - 1}, {0, point_cluster_grid::rows - 1}, {0, point_cluster_grid::slices - 1}};

struct point_cluster_depths {
    float near;
    float far;
};

// The slices the depths reach, or nothing when they miss the grid.
[[nodiscard]] std::optional<point_cluster_span> reached_slices(const point_cluster_grid& grid,
                                                               point_cluster_depths depths) noexcept;

struct point_cluster_plane {
    frame_vec3 normal{};
    float distance{};

    [[nodiscard]] float dot_coordinate(frame_vec3 point) const noexcept;
    void flip() noexcept;
};

[[nodiscard]] std::optional<point_cluster_plane> make_point_cluster_plane(frame_vec3 a, frame_vec3 b,
                                                                          frame_vec3 c) noexcept;

class point_cluster_ranges {
  public:
    explicit point_cluster_ranges(const point_cluster_grid& grid) noexcept;
    [[nodiscard]] std::optional<point_cluster_range> find(const frame_vec4& position_radius) const noexcept;

  private:
    [[nodiscard]] bool prepare_tiles() noexcept;

    const point_cluster_grid& grid_;
    std::array<point_cluster_plane, point_cluster_grid::columns + 1> columns_{};
    std::array<point_cluster_plane, point_cluster_grid::rows + 1> rows_{};
    bool tiles_valid_{};
};

} // namespace khaoz::render
