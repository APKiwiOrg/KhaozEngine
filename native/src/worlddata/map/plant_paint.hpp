#pragma once

#include "plant_chunk_view.hpp"

#include <cstddef>
#include <vector>

namespace khaoz::worlddata::map {

/// The status MapFoliageSupport.Classify gives a refusal of the surface compiler.
[[nodiscard]] plant_status plant_status_of(const refusal& error);

/// The status MapPreparedFoliageSupport.Sample gives a refusal from a point transformation.
[[nodiscard]] plant_status plant_point_transform_status(const refusal& error);

/// MapSurfacePaintOverride.Apply. Paints the faces of a compiled patch from one patch of a paint surface.
[[nodiscard]] plant_status plant_apply_world_paint(const fp::FpScope& scope, const ground_shape_view& target,
                                                   const effective_surface& source, const surface_patch& patch,
                                                   std::span<paint_coverage> paint);

/// Applies one compiled full-face override while preserving the target face order.
[[nodiscard]] std::optional<refusal> apply_compiled_world_paint(const ground_shape_view& target,
                                                                const surface_patch_view& patch,
                                                                const ground_shape_view& regions,
                                                                std::span<paint_coverage> paint) noexcept;

struct plant_face {
    patch_key_view patch;
    std::uint16_t slot_cell;
    std::uint8_t parent;
    std::uint16_t child;
};

struct plant_material_work {
    std::size_t allowed = 0;
    std::size_t kinds = 0;
    std::size_t regions = 0;
};

/// MapFoliageMaterials for one prepared chunk.
class plant_materials {
  public:
    explicit plant_materials(const plant_chunk_view& chunk);

    [[nodiscard]] paint_coverage coverage(const fp::FpScope& scope, const plant_face& face,
                                          const paint_coverage& painted, exact_xz point,
                                          plant_material_work* work) const noexcept;
    [[nodiscard]] plant_reason reason(const paint_coverage& coverage, std::uint8_t flags, std::uint16_t& visible,
                                      plant_material_work* work) const noexcept;

  private:
    const foliage::layer* layer_;
    std::vector<const foliage::material*> materials_;
    std::vector<const plant_paint_region*> regions_;
};

} // namespace khaoz::worlddata::map
