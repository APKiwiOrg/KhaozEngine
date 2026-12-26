#pragma once

#include "product_read.hpp"

#include <cstdint>
#include <memory>

namespace khaoz::worlddata::tiles {

/// Lists each deck whose box meets the region. It makes no request check, and a failed read leaves it empty.
[[nodiscard]] std::shared_ptr<const reach_channel> build_reach_channel(const fp::FpScope& scope,
                                                                       const product_view& view,
                                                                       std::uint64_t generation, region_coord region,
                                                                       std::int32_t plane, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
