#pragma once

#include "paint_regions.hpp"
#include "posed_surface.hpp"
#include "scene_acquisition_admission.hpp"

#include <cstdint>
#include <memory>
#include <memory_resource>
#include <span>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct terrain_partition_input {
    const surface_triangle& triangle;
    paint_coverage base_paint;
    std::span<const paint_region* const> regions;
    bool wall = false;
};

struct terrain_paint_source {
    std::string_view id;
    std::int32_t priority = 0;
    bool present = false;
};

struct terrain_partition {
    terrain_paint_source source;
    paint_coverage material;
    std::pmr::vector<exact_point> polygon;
};

struct terrain_partitions {
    std::shared_ptr<const scene_acquisition_admission::retention> ownership;
    std::pmr::vector<terrain_partition> rows;
    std::uint64_t retained_bytes;
    std::uint64_t peak_bytes;
};

using terrain_partition_result = std::variant<terrain_partitions, refusal>;

/// Builds the partition rows within the window's existing workspace.
[[nodiscard]] std::pmr::vector<terrain_partition>
partition_terrain_rows(const fp::FpScope& scope, const terrain_partition_input& input,
                       scene_acquisition_admission::workspace& admission, std::pmr::memory_resource& memory);

/// Builds the ordered paint partitions of one canonical face and borrows IDs from its published regions.
[[nodiscard]] terrain_partition_result
partition_terrain(const terrain_partition_input& input, const scene_acquisition_admission& admission,
                  std::pmr::memory_resource& memory = *std::pmr::get_default_resource()) noexcept;

} // namespace khaoz::worlddata::map
