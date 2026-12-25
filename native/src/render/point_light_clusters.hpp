#pragma once

#include "point_cluster_sweep.hpp"

#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render {

struct point_light_image {
    frame_vec4 position_radius{};
    frame_vec4 color_intensity{};
    frame_vec4 shadow_params{-1.0F, 0.0F, 0.0F, -1.0F};
};

static_assert(sizeof(point_light_image) == 48);

class point_light_clusters {
  public:
    static constexpr uint32_t count = point_cluster_grid::cluster_count;
    static constexpr uint32_t buffer_bytes = count * 17U * 4U * static_cast<uint32_t>(sizeof(uint32_t));

    // Without a grid every cluster falls back to the full light list.
    void build(std::span<const point_light_image> lights, const point_cluster_grid* grid);

    [[nodiscard]] std::span<const uint32_t> image() const noexcept { return std::span{image_}.first(used_); }
    [[nodiscard]] const auto& diagnostics() const noexcept { return diagnostics_; }
    [[nodiscard]] const auto& depth() const noexcept { return depth_; }
    [[nodiscard]] const auto& camera() const noexcept { return camera_; }

  private:
    struct candidate {
        point_cluster_range range;
        uint32_t light;
    };

    void mark_invalid();
    [[nodiscard]] bool assign(const point_cluster_grid& grid, std::span<const point_light_image> lights);
    [[nodiscard]] bool pack_cluster(const point_cluster_grid& grid, std::span<const point_light_image> lights,
                                    point_cluster_cell cell, std::span<const uint32_t> row);

    std::vector<uint32_t> image_;
    std::vector<candidate> candidates_;
    point_cluster_sweep sweep_;
    std::size_t used_{};
    uint32_t index_cursor_{};
    khaoz_render_point_cluster_diagnostics diagnostics_{};
    frame_vec4 depth_{};
    frame_vec4 camera_{};
};

} // namespace khaoz::render
