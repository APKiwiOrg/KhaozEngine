#pragma once

#include "map.hpp"

namespace khaoz::worlddata::nav {
[[nodiscard]] khaoz_status acquire_view(khaoz_worldstore_token token, std::shared_ptr<const view>& held);
[[nodiscard]] khaoz_status store_view(std::shared_ptr<const view> value, khaoz_worldstore_token& token);
} // namespace khaoz::worlddata::nav
