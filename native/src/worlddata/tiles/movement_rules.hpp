#pragma once

#include "movement.hpp"

#include <array>

namespace khaoz::worlddata::tiles {

struct crossing {
    std::int32_t dx, dz;
    std::uint32_t leaving, entering;
};

inline constexpr std::array crossings{
    crossing{-1, 0, collision_flag::wall_w, collision_flag::wall_e},
    crossing{1, 0, collision_flag::wall_e, collision_flag::wall_w},
    crossing{0, -1, collision_flag::wall_s, collision_flag::wall_n},
    crossing{0, 1, collision_flag::wall_n, collision_flag::wall_s},
    crossing{-1, -1, collision_flag::corner_sw, collision_flag::corner_ne},
    crossing{1, -1, collision_flag::corner_se, collision_flag::corner_nw},
    crossing{-1, 1, collision_flag::corner_nw, collision_flag::corner_se},
    crossing{1, 1, collision_flag::corner_ne, collision_flag::corner_sw},
};
static_assert(crossings.size() == direction_count);

constexpr std::int32_t offset_tile(std::int32_t value, std::int32_t delta) noexcept {
    return static_cast<std::int32_t>(static_cast<std::uint32_t>(value) + static_cast<std::uint32_t>(delta));
}

// Both sides of every inner edge are read, since a map that was not baked may set only one of them.
bool stand_with(auto&& flags, tile_coord tile, std::int32_t size) {
    using namespace collision_flag;
    if (size == 1)
        return (std::uint32_t{flags(tile.x, tile.z)} & blocked_flags) == 0;
    for (std::int32_t dz = 0; dz < size; ++dz) {
        for (std::int32_t dx = 0; dx < size; ++dx) {
            const std::uint32_t bits = flags(offset_tile(tile.x, dx), offset_tile(tile.z, dz));
            if ((bits & blocked_flags) || (dx + 1 < size && (bits & wall_e)) || (dz + 1 < size && (bits & wall_n)) ||
                (dx > 0 && (bits & wall_w)) || (dz > 0 && (bits & wall_s)))
                return false;
        }
    }
    return true;
}

bool step_one(auto& flags, std::int32_t x, std::int32_t z, const crossing& way) {
    const auto nx = offset_tile(x, way.dx), nz = offset_tile(z, way.dz);
    const std::uint32_t here = flags(x, z), target = flags(nx, nz);
    if ((here & way.leaving) || (target & (blocked_flags | way.entering)))
        return false;
    if (way.dx == 0 || way.dz == 0)
        return true;
    const auto& across = crossings.at(way.dx < 0 ? KHAOZ_TILES_DIRECTION_WEST : KHAOZ_TILES_DIRECTION_EAST);
    const auto& forward = crossings.at(way.dz < 0 ? KHAOZ_TILES_DIRECTION_SOUTH : KHAOZ_TILES_DIRECTION_NORTH);
    // Both straight routes around a diagonal have to be open.
    return (here & (across.leaving | forward.leaving)) == 0 && (target & (across.entering | forward.entering)) == 0 &&
           (flags(nx, z) & (blocked_flags | across.entering | forward.leaving)) == 0 &&
           (flags(x, nz) & (blocked_flags | forward.entering | across.leaving)) == 0;
}

bool step_with(auto&& flags, tile_coord tile, const crossing& way, std::int32_t size) {
    if (size == 1)
        return step_one(flags, tile.x, tile.z, way);
    for (std::int32_t dz = 0; dz < size; ++dz)
        for (std::int32_t dx = 0; dx < size; ++dx)
            if (!step_one(flags, offset_tile(tile.x, dx), offset_tile(tile.z, dz), way))
                return false;
    // The single steps miss the inner edges that run along the move, so the body must also stand where it arrives.
    return stand_with(flags, {offset_tile(tile.x, way.dx), offset_tile(tile.z, way.dz), tile.plane}, size);
}

} // namespace khaoz::worlddata::tiles
