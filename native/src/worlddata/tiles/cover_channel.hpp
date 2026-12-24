#pragma once

#include "product_read.hpp"

#include <cstdint>
#include <memory>

namespace khaoz::worlddata::tiles {

/// Plants every layer of the document over a region, whose planes share one batch. It does not make the request check,
/// and a value that the check refuses leaves it empty.
[[nodiscard]] std::shared_ptr<const cover_channel> build_cover_channel(const fp::FpScope& scope,
                                                                       const product_view& view,
                                                                       std::uint64_t generation, region_coord region,
                                                                       bool smooth_normals, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
