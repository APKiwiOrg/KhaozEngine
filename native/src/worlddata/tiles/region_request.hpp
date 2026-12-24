#pragma once

#include "khaoz/worlddata/tiles_read.hpp"

#include <cstdint>

namespace khaoz::worlddata::tiles {

/// The check that every channel read makes before any lookup, a warm one included.
[[nodiscard]] khaoz_status check_region_request(const fp::FpScope& scope, const version_lease& snapshot,
                                                const region_read_request& request, region_read_refusal& refusal);

/// The part of that check that the world description needs. It asks for no catalog, plane or region.
[[nodiscard]] khaoz_status check_description_request(const version_lease& snapshot, std::uint64_t expected_lineage,
                                                     region_read_refusal& refusal);

/// What a refusal of a whole world names. No region, plane or mask was asked.
[[nodiscard]] constexpr region_read_request refused_request(const world_read_request& request) noexcept {
    return {{}, 0, 0, request.expected_lineage, request.expected_binding};
}

/// The check that every read of the interiors makes before any lookup, a warm one included.
[[nodiscard]] khaoz_status check_interiors_request(const version_lease& snapshot, const world_read_request& request,
                                                   region_read_refusal& refusal);

} // namespace khaoz::worlddata::tiles
