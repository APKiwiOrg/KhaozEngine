#pragma once

#include "khaoz/worlddata/tiles_read.hpp"

#include <cstdint>

namespace khaoz::worlddata::tiles {

/// The check that every channel read makes before any lookup, a warm one included.
[[nodiscard]] khaoz_status check_region_request(const fp::FpScope& scope, const version_lease& snapshot,
                                                const region_read_request& request, region_read_refusal& refusal);

/// The steps that a Cover bit adds to that check, for a request that has passed the others. The public reads do not
/// call it yet and refuse both bits.
[[nodiscard]] khaoz_status check_cover_request(const fp::FpScope& scope, const version_lease& snapshot,
                                               const region_read_request& request, region_read_refusal& refusal);

/// The part of that check that the world description needs. It asks for no catalog, plane or region.
[[nodiscard]] khaoz_status check_description_request(const version_lease& snapshot, std::uint64_t expected_lineage,
                                                     region_read_refusal& refusal);

} // namespace khaoz::worlddata::tiles
