#pragma once

#include "plant_chunk_view.hpp"

#include "common/fp_scope.hpp"

#include <optional>

namespace khaoz::worlddata::map {

struct plant_rect {
    float min_x;
    float min_z;
    float max_x;
    float max_z;
};

struct plant_density_rect {
    foliage::coord minimum;
    foliage::coord maximum;
};

/// MapFoliageRasterReads.Samples: the samples that points of the chunk can read. Nothing for a chunk that reads none.
[[nodiscard]] std::optional<plant_density_rect>
plant_density_samples(const fp::FpScope& scope, const foliage::layer& layer, foliage::coord chunk) noexcept;

/// The density chunks touched by samples of the owned binary32 rectangle.
[[nodiscard]] std::optional<plant_density_rect>
plant_density_dependencies(const fp::FpScope& scope, const foliage::layer& layer, foliage::coord chunk) noexcept;

/// MapFoliageDistribution.Rectangle. Nothing when an edge leaves binary32.
[[nodiscard]] std::optional<plant_rect> plant_chunk_rectangle(const fp::FpScope& scope,
                                                              const plant_chunk_view& chunk) noexcept;

/// Whether the released raster coordinate of a world point lies on the raster.
[[nodiscard]] bool plant_on_raster(const fp::FpScope& scope, const foliage::layer& layer, float x, float z) noexcept;

/// MapFoliageDistribution.KnownOffRaster: no candidate of the rectangle can reach a preparation.
[[nodiscard]] bool plant_known_off_raster(const fp::FpScope& scope, const foliage::layer& layer,
                                          const plant_rect& rectangle) noexcept;

/// MapFoliageSupport.RasterDensity. Nothing when a sample lies in a chunk that is not resident.
[[nodiscard]] std::optional<float> plant_raster_density(const fp::FpScope& scope, const plant_chunk_view& chunk,
                                                        float x, float z) noexcept;

} // namespace khaoz::worlddata::map
