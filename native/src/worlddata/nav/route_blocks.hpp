#pragma once

#include "path_world.hpp"
#include "search_question.hpp"

namespace khaoz::worlddata::nav {

/// Where a body touches the ground on its way to a point: all along the line, or only where it lands from the air.
[[nodiscard]] constexpr khaoz_nav_segment on_ground_along(khaoz_nav_segment way, incoming_edge edge) noexcept {
    const bool walks = edge == incoming_edge::walk || edge == incoming_edge::stair;
    return {walks ? way.from : way.to, way.to};
}

/// The first block that a body touches along a line and that exists without being loaded.
[[nodiscard]] std::optional<block_place> missing_under(const path_world& world, uint32_t body,
                                                       khaoz_nav_segment line) noexcept;
/// The same for a whole route.
[[nodiscard]] std::optional<block_place> missing_under(const path_world& world, uint32_t body, khaoz_nav_vector start,
                                                       std::span<const raw_waypoint> route) noexcept;

} // namespace khaoz::worlddata::nav
