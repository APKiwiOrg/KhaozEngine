#pragma once

#include "point_cluster_sweep.hpp"
#include "water_volume_bounds.hpp"

#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render {

// The cluster image of the water bodies that dim the key light: a count per cluster, its record numbers, the records.
class water_volume_clusters {
  public:
    static constexpr uint32_t record_capacity = 4096;
    static constexpr uint32_t cluster_capacity = 32;
    static constexpr uint32_t overflow_count = 255;
    static constexpr uint32_t record_words = sizeof(water_volume_record) / sizeof(uint32_t);
    static constexpr uint32_t records_start = point_cluster_grid::cluster_count * (1 + cluster_capacity);
    // The last four words hold the caustic window, which no build writes.
    static constexpr uint32_t window_offset =
        (records_start + record_capacity * record_words) * static_cast<uint32_t>(sizeof(uint32_t));
    static constexpr uint32_t buffer_bytes = window_offset + static_cast<uint32_t>(sizeof(frame_vec4));

    // Without a grid there is no image and no record.
    void build(std::span<const water_volume_record> records, const point_cluster_grid* grid);

    [[nodiscard]] std::span<const uint32_t> image() const noexcept { return std::span{image_}.first(used_); }
    [[nodiscard]] const auto& diagnostics() const noexcept { return diagnostics_; }

  private:
    struct candidate {
        water_volume_box box;
        point_cluster_range range;
        uint32_t record;
    };

    void pack_cluster(const point_cluster_grid& grid, point_cluster_cell cell, std::span<const uint32_t> row);

    std::vector<uint32_t> image_;
    std::vector<candidate> candidates_;
    point_cluster_sweep sweep_;
    std::size_t used_{};
    khaoz_render_water_volumes diagnostics_{};
};

} // namespace khaoz::render
