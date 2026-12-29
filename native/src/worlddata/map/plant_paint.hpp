#pragma once

#include "plant_chunk_view.hpp"

namespace khaoz::worlddata::map {

/// The status MapFoliageSupport.Classify gives a refusal of the surface compiler.
[[nodiscard]] plant_status plant_status_of(const refusal& error);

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

/// MapFoliageMaterials.Coverage.
[[nodiscard]] paint_coverage plant_coverage(const fp::FpScope& scope, std::span<const plant_paint_region> regions,
                                            const plant_face& face, const paint_coverage& painted,
                                            exact_xz point) noexcept;

/// MapFoliageMaterials.Reason.
[[nodiscard]] plant_reason plant_material_reason(const foliage::layer& layer, const paint_coverage& coverage,
                                                 std::uint8_t flags, std::uint16_t& visible) noexcept;

} // namespace khaoz::worlddata::map
