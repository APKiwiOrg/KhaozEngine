#pragma once

#include "product_read.hpp"

#include <cstdint>
#include <memory>

namespace khaoz::worlddata::tiles {

/// Expects a view with a catalog and a request that check_region_request has admitted. A failed read leaves it empty.
[[nodiscard]] std::shared_ptr<const water_channel> build_water_channel(const fp::FpScope& scope,
                                                                       const product_view& view,
                                                                       std::uint64_t generation, region_coord region,
                                                                       std::int32_t plane, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
