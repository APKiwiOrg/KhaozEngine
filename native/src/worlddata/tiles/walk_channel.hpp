#pragma once

#include "product_read.hpp"

#include <cstdint>
#include <memory>

namespace khaoz::worlddata::tiles {

/// Keeps the rows of place_walk_rows. It makes no request check, and a failed read leaves it empty.
[[nodiscard]] std::shared_ptr<const walk_channel> build_walk_channel(const fp::FpScope& scope, const product_view& view,
                                                                     std::uint64_t generation, region_coord region,
                                                                     std::int32_t plane, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
