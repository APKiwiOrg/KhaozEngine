#pragma once

#include "khaoz/khaoz_nav.h"
#include "route_query.hpp"

namespace khaoz::worlddata::nav {
[[nodiscard]] khaoz_status acquire_search(khaoz_worldstore_token token, std::shared_ptr<route_query>& held);
} // namespace khaoz::worlddata::nav
