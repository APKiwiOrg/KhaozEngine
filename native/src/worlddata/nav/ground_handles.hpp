#pragma once

#include "map_ground.hpp"
#include "map_handles.hpp"
#include "world_handles.hpp"

namespace khaoz::worlddata::nav {

/// Does the work of a call on the ground of a view, of a whole map or of a path world. Only a plain map reads the
/// radius, and without one it takes its body's.
template <class Work> khaoz_status on_ground(khaoz_worldstore_token token, std::optional<float> radius, Work work) {
    std::shared_ptr<const view> map;
    auto status = acquire_view(token, map);
    if (status == KHAOZ_OK)
        return work(map_ground(*map, radius.value_or(static_cast<float>(map->owner->body.radius))));
    if (status != KHAOZ_ERROR_WRONG_KIND)
        return status;
    std::shared_ptr<const world_view> world;
    status = acquire_world(token, world);
    return status == KHAOZ_OK ? work(world_ground(*world)) : status;
}

} // namespace khaoz::worlddata::nav
