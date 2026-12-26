#pragma once

#include "product_read.hpp"

#include <cstdint>
#include <memory>

namespace khaoz::worlddata::tiles {

/// Cuts each drawable cell and keeps what the others store, halo included. A failed read leaves it empty.
[[nodiscard]] std::shared_ptr<const ground_channel> build_ground_channel(const fp::FpScope& scope,
                                                                         const product_view& view,
                                                                         std::uint64_t generation, region_coord region,
                                                                         std::int32_t plane, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
