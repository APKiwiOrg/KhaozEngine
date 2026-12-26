#pragma once

#include "point_cluster_ranges.hpp"

#include <array>
#include <optional>

namespace khaoz::render {

// A water body in render-relative metres, in the order the lit shaders read it.
struct water_volume_record {
    float min_x{};
    float min_z{};
    float max_x{};
    float max_z{};
    float surface_y{};
    float floor_y{};
    frame_vec3 attenuation{};
    float penumbra{};
    float caustic_layer{};
    float caustic_depth{};

    bool operator==(const water_volume_record&) const = default;
};

static_assert(sizeof(water_volume_record) == 48);

struct water_volume_box {
    frame_vec3 low{};
    frame_vec3 high{};

    [[nodiscard]] std::array<frame_vec3, 8> corners() const noexcept;
};

// Finds the clusters a water body may reach, wide enough for every rounding of the fragment's own lookup.
class water_volume_ranges {
  public:
    explicit water_volume_ranges(const point_cluster_grid& grid) noexcept;
    // The part of a body near the frame, so a missing floor or an ocean cannot overflow the corner arithmetic.
    [[nodiscard]] std::optional<water_volume_box> clip(const water_volume_record& record) const noexcept;
    [[nodiscard]] std::optional<point_cluster_range> find(const water_volume_box& box) const noexcept;

  private:
    [[nodiscard]] bool prepare_tiles() noexcept;

    const point_cluster_grid& grid_;
    float margin_{};
    float limit_{};
    std::array<point_cluster_plane, point_cluster_grid::columns + 1> columns_{};
    std::array<point_cluster_plane, point_cluster_grid::rows + 1> rows_{};
    bool tiles_valid_{};
};

// The faces and the bounds of one cluster.
class water_volume_cell {
  public:
    water_volume_cell(const point_cluster_grid& grid, point_cluster_cell cell) noexcept;
    // A cluster without six sound faces keeps every candidate.
    [[nodiscard]] bool reaches(const water_volume_box& box) const noexcept;

  private:
    [[nodiscard]] bool build(const point_cluster_grid& grid, point_cluster_cell cell) noexcept;
    [[nodiscard]] bool widen(const point_cluster_grid& grid, point_cluster_cell cell, float depth) noexcept;
    [[nodiscard]] bool overlaps(const water_volume_box& box) const noexcept;

    std::array<point_cluster_plane, 6> faces_{};
    water_volume_box bounds_;
    float scale_{};
    float bounds_epsilon_{};
    float depth_epsilon_;
    int slice_;
    bool sound_;
};

} // namespace khaoz::render
