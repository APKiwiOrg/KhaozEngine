#pragma once

#include "map_ground.hpp"
#include "map_handles.hpp"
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
