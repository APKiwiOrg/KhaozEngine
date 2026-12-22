#pragma once

#include "catalog.hpp"
#include "product_read.hpp"
#include "region.hpp"

#include <cstddef>
#include <cstdint>
#include <vector>

namespace khaoz::worlddata::tiles {

/// The part of the flat flags that holds one region, by plane, then Z, then X.
struct collision_region {
    region_coord region;
    std::size_t flag_offset, flag_count;
};

/// One change to the region dictionary of the managed map. KHAOZ_TILES_UPSERT adds the region.
struct collision_operation {
    region_coord region;
    khaoz_tiles_action action;
};

/// Shares nothing with the version it was derived from.
struct collision_result {
    std::int32_t plane_count = 0;
    std::vector<collision_region> regions;
    std::vector<std::uint16_t> flags;
    std::vector<collision_operation> operations;
};

struct tile_dimensions {
    std::int32_t x, z;
    bool operator==(const tile_dimensions&) const = default;
};

/// The sizes of an archetype after a raw count of quarter turns. An odd count swaps them.
[[nodiscard]] tile_dimensions rotated_dimensions(const catalog_archetype& archetype, std::int32_t rotation) noexcept;
/// The tiles an object covers. Its anchor has the lowest x and z.
[[nodiscard]] tile_rect footprint(const catalog_archetype& archetype, const region_object& object) noexcept;

/// Bakes the ground of every resident region, then every object. Empty when a read fails.
[[nodiscard]] collision_result bake_collision(const fp::FpScope& scope, const version& snapshot,
                                              product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
