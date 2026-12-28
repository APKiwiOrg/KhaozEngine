#pragma once

#include "khaoz/khaoz_worldstore.h"

namespace khaoz::worlddata::tiles {

[[nodiscard]] khaoz_status release_save_lock(khaoz_worldstore_token token);

} // namespace khaoz::worlddata::tiles
