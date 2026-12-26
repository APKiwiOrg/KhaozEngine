#pragma once

#include "product_read.hpp"

#include <cstdint>
#include <memory>

namespace khaoz::worlddata::tiles {

/// Needs no catalog. It makes no request check, and no part of it can fail to read.
[[nodiscard]] std::shared_ptr<const world_description> build_world_description(const product_view& view,
                                                                               std::uint64_t generation);

} // namespace khaoz::worlddata::tiles
