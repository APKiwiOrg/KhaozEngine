#include "water_bound_chunks.hpp"

namespace khaoz::worlddata::map {
namespace {

uint128 area(lattice_rect range) noexcept {
    const auto width = static_cast<std::uint64_t>(range.max_x) - static_cast<std::uint64_t>(range.min_x);
    const auto height = static_cast<std::uint64_t>(range.max_z) - static_cast<std::uint64_t>(range.min_z);
    return product(width, height);
}

} // namespace

water_bound_traversal water_bound_candidates(lattice_rect range) noexcept {
    if (range.min_x >= range.max_x || range.min_z >= range.max_z)
        return {};
    const lattice_rect slots{floor_slot(range.min_x), floor_slot(range.min_z), floor_slot(range.max_x - 1) + 1,
                             floor_slot(range.max_z - 1) + 1};
    return {area(slots), area(range)};
}

} // namespace khaoz::worlddata::map
