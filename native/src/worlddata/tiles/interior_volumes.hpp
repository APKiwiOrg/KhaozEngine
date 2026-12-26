#pragma once

#include "product_read.hpp"

#include <cstdint>
#include <memory>

namespace khaoz::worlddata::tiles {

/// The volumes, roofs and unsafe walls of the whole world. The view needs its catalog. It makes no request check, and a
/// failed read leaves it empty.
[[nodiscard]] std::shared_ptr<const world_interiors> build_world_interiors(const fp::FpScope& scope,
                                                                           const product_view& view,
                                                                           std::uint64_t generation,
                                                                           product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
