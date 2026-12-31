#pragma once

#include "world_ground.hpp"

namespace khaoz::worlddata::nav {
using held_blocks = std::vector<std::shared_ptr<const block>>;
[[nodiscard]] khaoz_status acquire_blocks(khaoz_worldstore_token token, std::shared_ptr<const held_blocks>& held);
[[nodiscard]] khaoz_status acquire_world(khaoz_worldstore_token token, world_view& held,
                                         const std::shared_ptr<class route_query>& search = {}, bool resume = false);
/// The blocks that a falling body holds.
[[nodiscard]] khaoz_status acquire_drop(khaoz_worldstore_token token, std::shared_ptr<const class world_hold>& held);
khaoz_status store_route(std::shared_ptr<class world_hold> held, khaoz_worldstore_token& token);
} // namespace khaoz::worlddata::nav
