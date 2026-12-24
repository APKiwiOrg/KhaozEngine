#include "movement.hpp"

#include <array>

namespace khaoz::worlddata::tiles {
namespace {

using namespace collision_flag;

/// One move with the bit that bars it on the tile it leaves and the bit on the tile it enters.
struct crossing {
    std::int32_t dx, dz;
    std::uint32_t leaving, entering;
};

/// Indexed by khaoz_tiles_direction.
constexpr std::array crossings{
    crossing{-1, 0, wall_w, wall_e},        crossing{1, 0, wall_e, wall_w},
    crossing{0, -1, wall_s, wall_n},        crossing{0, 1, wall_n, wall_s},
    crossing{-1, -1, corner_sw, corner_ne}, crossing{1, -1, corner_se, corner_nw},
    crossing{-1, 1, corner_nw, corner_se},  crossing{1, 1, corner_ne, corner_sw},
};
static_assert(crossings.size() == direction_count);

tile_coord moved(tile_coord tile, const crossing& way) noexcept {
    return {wrap_add(tile.x, way.dx), wrap_add(tile.z, way.dz), tile.plane};
}

bool without(const collision_map_view& map, tile_coord tile, std::uint32_t bits) {
    return (std::uint32_t{flags_at(map, tile)} & bits) == 0;
}

bool clear(const collision_map_view& map, tile_coord from, const crossing& way) {
    return without(map, from, way.leaving) && without(map, moved(from, way), blocked_flags | way.entering);
}

/// A diagonal also needs both ways around it, each made of two straight crossings.
bool tile_can_step(const collision_map_view& map, tile_coord tile, const crossing& way) {
    if (!clear(map, tile, way))
        return false;
    if (way.dx == 0 || way.dz == 0)
        return true;
    const auto& along_x = crossings.at(way.dx < 0 ? KHAOZ_TILES_DIRECTION_WEST : KHAOZ_TILES_DIRECTION_EAST);
    const auto& along_z = crossings.at(way.dz < 0 ? KHAOZ_TILES_DIRECTION_SOUTH : KHAOZ_TILES_DIRECTION_NORTH);
    return clear(map, tile, along_x) && clear(map, tile, along_z) && clear(map, moved(tile, along_x), along_z) &&
           clear(map, moved(tile, along_z), along_x);
}

/// Asks about every tile of a body in Z then X order and stops at the first refusal.
template <class Allows> bool every_tile(tile_coord tile, std::int32_t size, Allows allows) {
    for (std::int32_t dz = 0; dz < size; ++dz)
        for (std::int32_t dx = 0; dx < size; ++dx)
            if (!allows(tile_coord{wrap_add(tile.x, dx), wrap_add(tile.z, dz), tile.plane}, dx, dz))
                return false;
    return true;
}

} // namespace

tile_offset direction_offset(std::uint8_t direction) {
    const auto& way = crossings.at(direction);
    return {way.dx, way.dz};
}

bool check_size(std::int32_t size, product_outcome& outcome) noexcept {
    if (size < 1)
        fail_argument(outcome, KHAOZ_TILES_PARAMETER_AGENT_SIZE);
    return size >= 1;
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the direction before the size, as in CanStep.
bool check_step(std::uint8_t direction, std::int32_t size, product_outcome& outcome) noexcept {
    if (!check_size(size, outcome))
        return false;
    if (direction >= crossings.size())
        fail_argument(outcome, KHAOZ_TILES_PARAMETER_D);
    return direction < crossings.size();
}

bool can_stand(const collision_map_view& map, tile_coord tile, std::int32_t size) {
    return every_tile(tile, size, [&](tile_coord part, std::int32_t dx, std::int32_t dz) {
        // A wall inside the body refuses from either of its two tiles. The outer edges do not count.
        std::uint32_t bits = blocked_flags;
        if (dx + 1 < size)
            bits |= wall_e;
        if (dz + 1 < size)
            bits |= wall_n;
        if (dx > 0)
            bits |= wall_w;
        if (dz > 0)
            bits |= wall_s;
        return without(map, part, bits);
    });
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the direction before the size, as in CanStep.
bool can_step(const collision_map_view& map, tile_coord tile, std::uint8_t direction, std::int32_t size) {
    const auto& way = crossings.at(direction);
    return every_tile(tile, size,
                      [&](tile_coord part, std::int32_t, std::int32_t) { return tile_can_step(map, part, way); }) &&
           (size == 1 || can_stand(map, moved(tile, way), size));
}

} // namespace khaoz::worlddata::tiles
