#pragma once

#include "product_read.hpp"
#include "water_mask.hpp"

#include <cstdint>

namespace khaoz::worlddata::tiles {

/// Whether a tile draws and its underlay is the key of a water material. An overlay plays no part.
[[nodiscard]] bool is_water(const version& snapshot, tile_coord tile, product_outcome& outcome);
[[nodiscard]] bool is_water(const product_view& view, tile_coord tile, product_outcome& outcome);
[[nodiscard]] inline bool water_material(const catalog_material* material, std::uint8_t settings) noexcept {
    return material && material->kind == material_kind::water && (settings & tile_setting::NoDraw) == 0;
}

/// The water of one region and plane in world tiles, each surface 2 cm under the highest corner of its body. Beside its
/// own region it depends on the ones to the east, north and northeast, resident or not, and on the northwest one while
/// the north one is not resident. These wrap with the tile coordinates at the domain's ends. The first failure leaves
/// nothing.
[[nodiscard]] water_product collect_water(const fp::FpScope& scope, const version& snapshot, region_coord region,
                                          std::int32_t plane, product_outcome& outcome);

/// The same through a view with a catalog that the caller already holds.
[[nodiscard]] water_product region_water(const fp::FpScope& scope, const product_view& view, region_coord region,
                                         std::int32_t plane, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
