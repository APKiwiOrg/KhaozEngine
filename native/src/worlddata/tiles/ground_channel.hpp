#pragma once

#include "product_read.hpp"

#include <cstdint>
#include <memory>

namespace khaoz::worlddata::tiles {

/// Cuts each drawable cell, the halo included, and keeps the stored keys, settings, shape and rotation of the others. A
/// halo cell outside the signed 32-bit range stays clear. The handle owns the rows and holds no version. A failed read
/// leaves it empty.
[[nodiscard]] std::shared_ptr<const ground_channel> build_ground_channel(const fp::FpScope& scope,
                                                                         const product_view& view,
                                                                         std::uint64_t generation, region_coord region,
                                                                         std::int32_t plane, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
