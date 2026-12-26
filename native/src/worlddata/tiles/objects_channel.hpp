#pragma once

#include "product_read.hpp"

#include <cstdint>
#include <memory>

namespace khaoz::worlddata::tiles {

/// Places every object of a region on one plane. It makes no request check, and a failed read leaves it empty.
[[nodiscard]] std::shared_ptr<const objects_channel>
build_objects_channel(const fp::FpScope& scope, const product_view& view, std::uint64_t generation, region_coord region,
                      std::int32_t plane, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
