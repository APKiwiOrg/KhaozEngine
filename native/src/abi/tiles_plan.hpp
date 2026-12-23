#pragma once

#include "khaoz/khaoz_worldstore.h"

#include <memory>

namespace khaoz::worlddata::tiles {

struct clearance_plan;

/// Shares the plan of a live token. The plan then stays usable after its token is released.
[[nodiscard]] khaoz_status acquire_clearance_plan(khaoz_worldstore_token token,
                                                  std::shared_ptr<const clearance_plan>& retained);

} // namespace khaoz::worlddata::tiles
