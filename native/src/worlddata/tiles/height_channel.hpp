#pragma once

#include "product_read.hpp"

#include <cstdint>
#include <memory>

namespace khaoz::worlddata::tiles {

/// Reads each corner at its wrapped tile, legacy and strict, as read_corner does. The handle owns the rows and holds no
/// version. A failed read leaves it empty.
[[nodiscard]] std::shared_ptr<const height_channel> build_height_channel(const fp::FpScope& scope,
                                                                         const product_view& view,
                                                                         std::uint64_t generation, region_coord region,
                                                                         std::int32_t plane, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
