#pragma once

#include "point_cluster_ranges.hpp"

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
    static constexpr uint32_t count =
        point_cluster_grid::columns * point_cluster_grid::rows * point_cluster_grid::slices;
    static constexpr uint32_t buffer_bytes = count * 17U * 4U * static_cast<uint32_t>(sizeof(uint32_t));

    void build(std::span<const point_light_image> lights, const khaoz_render_frame_view& view,
               const khaoz_render_point_cluster_view& cluster_view);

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
    [[nodiscard]] bool pack_cluster(const point_cluster_grid& grid, std::span<const point_light_image> lights, int x,
                                    int y, int z);

    std::vector<uint32_t> image_;
    std::vector<candidate> candidates_;
    std::vector<std::size_t> slice_candidates_;
    std::vector<std::size_t> row_candidates_;
    std::size_t used_{};
    uint32_t index_cursor_{};
    khaoz_render_point_cluster_diagnostics diagnostics_{};
    frame_vec4 depth_{};
    frame_vec4 camera_{};
};

} // namespace khaoz::render
