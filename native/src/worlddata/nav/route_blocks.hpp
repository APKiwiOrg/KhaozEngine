#pragma once

#include "path_world.hpp"
#include "search_question.hpp"

namespace khaoz::worlddata::nav {

/// Where a body touches the ground on its way to a point: all along the line, or only where it lands from the air.
[[nodiscard]] constexpr khaoz_nav_segment on_ground_along(khaoz_nav_segment way, incoming_edge edge) noexcept {
    const bool walks = edge == incoming_edge::walk || edge == incoming_edge::stair;
    return {walks ? way.from : way.to, way.to};
}

/// How far a body reaches on a route.
enum class route_reach : uint8_t {
    footprint,
    rests ///< Half a cell farther along each axis, because its height at rest there depends on the next columns too.
};

/// The first block that a body touches along a line and that exists without being loaded.
[[nodiscard]] std::optional<block_place> missing_under(const path_world& world, uint32_t body,
                                                       khaoz_nav_segment line) noexcept;
/// The first block that exists without being loaded within the reach of a body on a whole route.
[[nodiscard]] std::optional<block_place> missing_under(const path_world& world, uint32_t body, khaoz_nav_vector start,
                                                       std::span<const raw_waypoint> route, route_reach reach) noexcept;
/// The first block that exists without being loaded within the reach of the search for the way back from an edge.
[[nodiscard]] std::optional<block_place> missing_around(const path_world& world, uint32_t body,
                                                        khaoz_nav_vector start) noexcept;

} // namespace khaoz::worlddata::nav
