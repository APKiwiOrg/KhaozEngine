#pragma once

#include "map_ground.hpp"
#include "map_handles.hpp"
#include "way_back.hpp"
#include "world_handles.hpp"

namespace khaoz::worlddata::nav {

/// Yes or no, or that the ground could not tell without a block that is not loaded.
template <class Ground> [[nodiscard]] uint8_t verdict(const Ground& ground, bool admitted) noexcept {
    return ground.waits() ? uint8_t{KHAOZ_NAV_VERDICT_BLOCK} : static_cast<uint8_t>(admitted);
}

[[nodiscard]] inline khaoz_nav_block_need need(const world_ground& ground) noexcept {
    const auto place = ground.lacking();
    return place ? khaoz_nav_block_need{{place->x, place->z}, 1} : khaoz_nav_block_need{};
}

[[nodiscard]] inline khaoz_nav_world_verdict world_verdict(const world_ground& ground, bool admitted) noexcept {
    return {need(ground), verdict(ground, admitted), {}};
}

/// Whether a route can start at a point. One that first goes back from an edge starts in the cell it goes back to.
template <class Ground>
[[nodiscard]] uint8_t start_verdict(const Ground& ground, khaoz_nav_vector feet, std::optional<node>& cell) noexcept {
    const bool stands = admits(ground, feet);
    if (!stands && !ground.waits())
        if (const auto place = way_back(ground, feet)) {
            cell = place;
            return KHAOZ_NAV_VERDICT_BACK;
        }
    return verdict(ground, stands);
}

/// The answer to a segment under one of the rules.
template <class Ground>
[[nodiscard]] bool allows(const Ground& ground, uint32_t rule, khaoz_nav_segment segment) noexcept {
    if (rule == KHAOZ_NAV_SEGMENT_BACK)
        return steps_back(ground, segment);
    segment_request request(ground, segment, rule == KHAOZ_NAV_SEGMENT_WALK);
    request.advance();
    return request.accepted();
}

/// Does the work of a call on the ground of a view. Only a plain map reads the radius, or else that of its body.
template <class Work> khaoz_status on_ground(khaoz_worldstore_token token, std::optional<float> radius, Work work) {
    std::shared_ptr<const view> map;
    auto status = acquire_view(token, map);
    if (status == KHAOZ_OK)
        return work(map_ground(*map, radius.value_or(static_cast<float>(map->owner->body.radius))));
    if (status != KHAOZ_ERROR_WRONG_KIND)
        return status;
    world_view world;
    status = acquire_world(token, world);
    return status == KHAOZ_OK ? work(world_ground(world)) : status;
}

} // namespace khaoz::worlddata::nav
