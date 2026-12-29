#pragma once

#include "paint_regions.hpp"
#include "posed_surface.hpp"

#include <cstdint>
#include <memory_resource>
#include <optional>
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

struct terrain_partition {
    std::optional<std::string_view> paint_id;
    paint_coverage material;
    std::pmr::vector<exact_point> polygon;
};

struct terrain_partitions {
    std::pmr::vector<terrain_partition> rows;
    std::uint64_t retained_bytes;
    std::uint64_t peak_bytes;
};

struct terrain_partition_allowance {
    std::uint64_t limit;
    std::uint64_t already_prepared = 0;
};

using terrain_partition_result = std::variant<terrain_partitions, refusal>;

/// Builds the ordered paint partitions of one canonical face and borrows IDs from its published regions.
[[nodiscard]] terrain_partition_result
partition_terrain(const terrain_partition_input& input, terrain_partition_allowance allowance,
                  std::pmr::memory_resource& memory = *std::pmr::get_default_resource()) noexcept;

} // namespace khaoz::worlddata::map
