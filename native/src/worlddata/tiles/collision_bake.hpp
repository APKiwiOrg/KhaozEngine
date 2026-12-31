#pragma once

#include "catalog.hpp"
#include "live_map.hpp"
#include "product_read.hpp"
#include "region_things.hpp"

#include <cstddef>
#include <cstdint>
#include <map>
#include <span>
#include <vector>

namespace khaoz::worlddata::tiles {

/// The part of the flat flags that holds one region, by plane, then Z, then X.
struct collision_region {
    region_coord region;
    std::size_t flag_offset, flag_count;
};

/// One change to the regions of the managed map. KHAOZ_TILES_UPSERT adds the region, KHAOZ_TILES_REMOVE drops it.
struct collision_operation {
    region_coord region;
    khaoz_tiles_action action;
    bool operator==(const collision_operation&) const = default;
};

/// Shares nothing with the version it was derived from.
struct collision_result {
    std::int32_t plane_count = 0;
    std::vector<collision_region> regions;
    std::vector<std::uint16_t> flags;
    std::vector<collision_operation> operations;
};

/// A result under construction. A mark outside its regions is dropped, as in the managed map.
class flag_canvas {
  public:
    /// Reserves the flags of every region that the caller is going to add.
    flag_canvas(std::int32_t plane_count, std::size_t region_count);

    [[nodiscard]] std::int32_t plane_count() const noexcept { return result_.plane_count; }

    /// Adds a region with clear flags.
    void add(region_coord region);
    /// The flags of every plane, or nothing when the region has no storage.
    [[nodiscard]] std::span<std::uint16_t> planes(region_coord region);
    /// The flags of one valid plane, or nothing when the region has no storage.
    [[nodiscard]] std::span<std::uint16_t> layer(region_coord region, std::int32_t plane);
    void mark(tile_coord tile, std::uint16_t bits);
    /// Blocks a nonempty rectangle whose far edges fit. It visits no more regions than are stored.
    void block(const tile_rect& area, std::int32_t plane);

    [[nodiscard]] collision_result finish(std::vector<collision_operation> operations) &&;

  private:
    collision_result result_;
    std::map<block_key, std::size_t> offsets_;
};

/// A part of one region in local tiles, with exclusive far edges.
struct local_area {
    std::int32_t x0, z0, x1, z1;
};

/// The tiles of a rectangle that belong to a region. An edge is empty where the two don't meet.
[[nodiscard]] local_area part_of(region_coord region, const tile_rect& area) noexcept;

struct tile_dimensions {
    std::int32_t x, z;
    bool operator==(const tile_dimensions&) const = default;
};

/// The sizes of an archetype after a raw count of quarter turns. An odd count swaps them.
[[nodiscard]] tile_dimensions rotated_dimensions(const catalog_archetype& archetype, std::int32_t rotation) noexcept;
/// The tiles an object covers. Its anchor has the lowest x and z.
[[nodiscard]] tile_rect footprint(const catalog_archetype& archetype, const object_ref& object) noexcept;

/// Whether the ground of a tile blocks. Its settings stay unread when it has no underlay.
[[nodiscard]] bool ground_blocked(const region_block& body, std::int32_t plane, std::int32_t index,
                                  product_outcome& outcome);
/// Bakes the ground of a region on every plane of the canvas.
void bake_region_ground(const product_view& view, region_coord region, flag_canvas& canvas, product_outcome& outcome);
/// Adds the flags of one object, also outside the region that lists it.
void apply_object(const catalog_data& catalog, const object_ref& object, region_coord region, flag_canvas& canvas,
                  product_outcome& outcome);

/// Bakes the ground of every resident region, then every object. Empty when a read fails.
[[nodiscard]] collision_result bake_collision(const fp::FpScope& scope, const version& snapshot,
                                              product_outcome& outcome);

/// Bakes directly into the blocks that the live map will share with its managed view.
[[nodiscard]] std::vector<live_map_change>
bake_map_blocks(const product_view& view, std::span<const std::uint64_t> ground_rows, product_outcome& outcome);

/// Fills a new region's planes before it is published.
void bake_ground_block(const region_block& body, native_block& block, std::int32_t plane_count,
                       product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
