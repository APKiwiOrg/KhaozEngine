#pragma once

#include "plant_chunk_summary.hpp"

#include "common/fp_scope.hpp"
#include "render/animation/lanes.hpp"

#include <cstdint>
#include <optional>
#include <span>

namespace khaoz::worlddata::map {

/// The rows of a chunk with the extent of each model of its table.
struct plant_posed_rows {
    std::span<const tiles::world_matrix> transforms;
    std::span<const std::int32_t> model_indices;
    std::span<const plant_model_extent* const> extents;
};

/// The box around all posed models with their padding, or none when a corner is not finite.
[[nodiscard]] std::optional<plant_box> plant_row_bounds(const fp::FpScope& scope, const plant_posed_rows& rows,
                                                        render::animation::lanes::form form) noexcept;

} // namespace khaoz::worlddata::map
