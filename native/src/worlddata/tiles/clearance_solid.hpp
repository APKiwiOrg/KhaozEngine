#pragma once

#include "clearance_geometry.hpp"

#include <cstdint>
#include <optional>
#include <vector>

namespace khaoz::worlddata::tiles {

/// The accepted cell sizes, in mesh units.
inline constexpr float min_solid_cell = 0.02F, max_solid_cell = 1.0F;

/// The largest grid, as cells along x times cells along z.
inline constexpr std::int64_t max_solid_cells = 4'194'304;

/// The reasons in the order of their checks. The managed solid lacks the last one and visits every sample.
enum class solid_fault : std::uint8_t { none, cell_size, too_many_cells, too_many_samples };

/// The planar grid of a solid, or the reason against it. The axes are zero when there is a fault.
struct solid_grid {
    solid_fault fault = solid_fault::none;
    /// Zero when the cell size is at fault, and at most the largest i64.
    std::int64_t requested_cells = 0;
    std::int32_t cells_x = 0, cells_z = 0;
};

struct solid_result;

/// A volume filled from the lowest corner of its mesh up to the highest sample in each planar cell.
class clearance_solid {
  private:
    friend solid_result build_solid(const fp::FpScope& scope, const clearance_mesh& mesh, float cell_size);
    friend float depth_at(const fp::FpScope& scope, const clearance_solid& solid, const vec3& local) noexcept;
    clearance_solid() = default;

    struct column {
        float top, planar_depth;
    };

    float cell_size_ = 0.0F;
    vec3 lowest_{};
    std::int32_t cells_x_ = 0, cells_z_ = 0;
    std::vector<column> columns_;
};

/// The solid is present exactly when there is no fault.
struct solid_result {
    std::optional<clearance_solid> solid;
    solid_fault fault = solid_fault::none;
    /// As in solid_grid.
    std::int64_t requested_cells = 0;
};

/// Bits of the product mask of prepare_clearance_geometry.
inline constexpr std::uint8_t samples_product = 1, solid_product = 2;

/// A product is present, with its own outcome, exactly when its bit is set and the mesh was accepted.
struct geometry_result {
    mesh_result mesh;
    std::optional<samples_result> samples;
    std::optional<solid_result> solid;
};

/// Makes every check of build_solid without storage. It walks the sample rows, not the samples.
[[nodiscard]] solid_grid lay_out_solid(const fp::FpScope& scope, const clearance_mesh& mesh, float cell_size) noexcept;

/// Fills the grid from samples at half the cell size, as the managed ClearanceSolid does.
[[nodiscard]] solid_result build_solid(const fp::FpScope& scope, const clearance_mesh& mesh, float cell_size);

/// How far a point in mesh space lies inside the solid, or zero outside it. A NaN height over a filled cell gives NaN.
[[nodiscard]] float depth_at(const fp::FpScope& scope, const clearance_solid& solid, const vec3& local) noexcept;

/// Samples at the cell size and builds the solid, each only for its bit. Neither depends on the outcome of the other.
[[nodiscard]] geometry_result prepare_clearance_geometry(const fp::FpScope& scope, mesh_view input, float cell_size,
                                                         std::uint8_t products);

} // namespace khaoz::worlddata::tiles
