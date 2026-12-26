#pragma once

#include "product_read.hpp"

#include <cstdint>
#include <memory>

namespace khaoz::worlddata::tiles {

/// Expects a view with a catalog and a request that check_region_request has admitted. No read of a catalog can fail.
[[nodiscard]] std::shared_ptr<const materials_channel> build_materials_channel(const product_view& view,
                                                                               std::uint64_t generation);

} // namespace khaoz::worlddata::tiles
