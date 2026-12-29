#include "movement_rules.hpp"

namespace khaoz::worlddata::tiles {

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
    return stand_with([&](auto x, auto z) { return flags_at(map, {x, z, tile.plane}); }, tile.x, tile.z, size);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Keeps the direction before the size, as in CanStep.
bool can_step(const collision_map_view& map, tile_coord tile, std::uint8_t direction, std::int32_t size) {
    return step_with([&](auto x, auto z) { return flags_at(map, {x, z, tile.plane}); }, tile.x, tile.z,
                     crossings.at(direction), size);
}

} // namespace khaoz::worlddata::tiles
