#pragma once

#include "product_read.hpp"

#include <cstdint>
#include <memory>

namespace khaoz::worlddata::tiles {

/// Expects a view with a catalog. It makes no request check, and no read of a catalog can fail.
[[nodiscard]] std::shared_ptr<const archetypes_channel> build_archetypes_channel(const product_view& view,
                                                                                 std::uint64_t generation);

} // namespace khaoz::worlddata::tiles
