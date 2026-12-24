#pragma once

#include "collision_map.hpp"
#include "product_read.hpp"

#include <cstdint>

namespace khaoz::worlddata::tiles {

/// The movement bits of the managed TileCollisionFlags, beside blocked_flags.
namespace collision_flag {
inline constexpr std::uint16_t wall_n = 2, wall_e = 4, wall_s = 8, wall_w = 16;
inline constexpr std::uint16_t corner_ne = 32, corner_nw = 64, corner_se = 128, corner_sw = 256;
} // namespace collision_flag

/// The khaoz_tiles_direction values count from zero, in the order in which the managed search tries them.
inline constexpr std::uint8_t direction_count = 8;

struct tile_offset {
    std::int32_t dx, dz;
};

/// The move of a direction below direction_count.
[[nodiscard]] tile_offset direction_offset(std::uint8_t direction);

/// The managed argument checks, which a caller settles before the pure rules below.
[[nodiscard]] bool check_size(std::int32_t size, product_outcome& outcome) noexcept;
/// Checks the size first, then the khaoz_tiles_direction.
[[nodiscard]] bool check_step(std::uint8_t direction, std::int32_t size, product_outcome& outcome) noexcept;

/// Whether a body of size by size tiles fits with its lowest x and z on the tile. Offsets wrap in 32 bits.
[[nodiscard]] bool can_stand(const collision_map_view& map, tile_coord tile, std::int32_t size);
/// Whether every tile of the body can take one step and the body can stand where it arrives.
[[nodiscard]] bool can_step(const collision_map_view& map, tile_coord tile, std::uint8_t direction, std::int32_t size);

} // namespace khaoz::worlddata::tiles
