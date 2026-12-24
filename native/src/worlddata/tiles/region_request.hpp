#pragma once

#include "khaoz/worlddata/tiles_read.hpp"

namespace khaoz::worlddata::tiles {

/// The check that every channel read makes before any lookup, a warm one included. A refusal returns
/// KHAOZ_ERROR_INVALID_ARGUMENT and fills the record. An empty lease is a stale handle, which leaves it alone.
[[nodiscard]] khaoz_status check_region_request(const fp::FpScope& scope, const version_lease& snapshot,
                                                const region_read_request& request, region_read_refusal& refusal);

} // namespace khaoz::worlddata::tiles
