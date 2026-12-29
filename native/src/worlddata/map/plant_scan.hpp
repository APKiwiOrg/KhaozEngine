#pragma once

#include "plant_raster.hpp"

#include "worlddata/terrain/cover.hpp"

#include <optional>
#include <variant>

namespace khaoz::worlddata::map {

/// Only a candidate on the raster prepares its chunk.
enum class plant_candidate_place : std::uint8_t { clipped, off_raster, on_raster };

struct plant_candidate {
    terrain::cover_candidate at;
    plant_candidate_place place;
};

/// The candidates of one chunk in the order of MapFoliageDistribution.Scan.
class plant_scan {
  public:
    /// Or the status with which C# refuses the chunk before its first candidate. An area clips as Query does.
    [[nodiscard]] static std::variant<plant_scan, plant_status>
    of(const fp::FpScope& scope, const plant_chunk_view& chunk, std::optional<plant_rect> area = std::nullopt) noexcept;

    /// False after the last candidate.
    [[nodiscard]] bool next(const fp::FpScope& scope, plant_candidate& candidate) noexcept;

  private:
    plant_scan(const plant_chunk_view& chunk, const plant_rect& clip) noexcept : chunk_(&chunk), clip_(clip) {}

    const plant_chunk_view* chunk_;
    plant_rect clip_;
    std::int64_t min_x_ = 0;
    std::int64_t max_x_ = -1;
    std::int64_t max_z_ = -1;
    std::int64_t x_ = 0;
    std::int64_t z_ = 0;
};

} // namespace khaoz::worlddata::map
