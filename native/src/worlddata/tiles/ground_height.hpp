#pragma once

#include "ground_lattice.hpp"

namespace khaoz::worlddata::tiles {

/// The height of the triangle drawn under a point. A plane or a position outside the document, a tile that draws
/// nothing and a failed read all find none. Only the failed read records an outcome.
[[nodiscard]] height_result sample_ground(const fp::FpScope& scope, const version& snapshot, height_request request,
                                          product_outcome& outcome);

[[nodiscard]] height_result drawn_height(const fp::FpScope& scope, const product_view& view, height_request request,
                                         product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
