#pragma once

#include "plant_normals.hpp"
#include "plant_pose_geometry.hpp"
#include "support_selection.hpp"

namespace khaoz::worlddata::map {

enum class plant_cell_check : std::uint8_t {
    unchecked,
    constant,
    room,
    other_lattice,
    footprint,
    faces,
    height,
    scope,
    exact_result
};

struct plant_cell_address {
    std::int64_t x;
    std::int64_t z;
};

struct plant_proof_cell {
    plant_cell_address address;
    patch_key_view patch;
    std::uint16_t slot;
    bool fallback;
};

[[nodiscard]] std::optional<plant_cell_address> plant_cell_at(row_direction rows, exact_xz point) noexcept;

struct plant_cell_heights {
    exact_value minimum;
    exact_value maximum;
};

[[nodiscard]] std::optional<plant_cell_heights> plant_proof_heights(const ground_shape_view& shape,
                                                                    std::span<const ground_face> faces,
                                                                    const plant_exact_rect& area,
                                                                    std::int32_t height_denominator) noexcept;

/// The conditions under which every binary32 point of a unit cell has the same support projection.
class plant_cell_proof {
  public:
    [[nodiscard]] static std::optional<plant_cell_proof>
    create(const fp::FpScope& scope, const membership_cold_view& input, const membership_bound_context& context,
           const effective_surface& grid, const foliage::binding& binding, plant_exact_rect window);

    [[nodiscard]] plant_cell_check check(const plant_proof_cell& cell) const noexcept;
    [[nodiscard]] const membership_space_index& spaces() const noexcept { return input_->spaces(); }

  private:
    plant_cell_proof(const membership_cold_view& input, const membership_bound_context& context,
                     const effective_surface& grid, foliage::support_kind kind, plant_exact_rect window)
        : input_(&input), context_(&context), grid_(&grid), kind_(kind), window_(window) {}
    const membership_cold_view* input_;
    const membership_bound_context* context_;
    const effective_surface* grid_;
    foliage::support_kind kind_;
    plant_exact_rect window_;
    exact_value reference_;
    exact_value low_;
    exact_value high_;
    std::vector<membership_rect> rooms_;
    plant_bounds_index other_reads_;
    std::vector<const effective_surface*> floors_;
    std::vector<const space_footprint*> footprints_;
};

} // namespace khaoz::worlddata::map
