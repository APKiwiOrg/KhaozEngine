#pragma once

#include "abi_guard.hpp"
#include "physics/world/world.hpp"

namespace khaoz::abi {

template <class Lock, class F> khaoz_status with_world(khaoz_token token, F&& action) noexcept {
    return guard([&]() -> khaoz_status {
        std::shared_ptr<physics::World> world;
        const auto status = physics::World::acquire(token, world);
        if (status != KHAOZ_OK)
            return status;
        const Lock lock(world->mutex);
        if (world->destroyed)
            return KHAOZ_ERROR_STALE_HANDLE;
        return action(*world);
    });
}

} // namespace khaoz::abi
