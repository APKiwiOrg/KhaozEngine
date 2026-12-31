#pragma once

#include "world_ground.hpp"

namespace khaoz::worlddata::nav {
using held_blocks = std::vector<std::shared_ptr<const block>>;
[[nodiscard]] khaoz_status acquire_blocks(khaoz_worldstore_token token, std::shared_ptr<const held_blocks>& held);
[[nodiscard]] khaoz_status acquire_world(khaoz_worldstore_token token, std::shared_ptr<const world_view>& held);
} // namespace khaoz::worlddata::nav
