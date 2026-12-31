#pragma once

#include "ground_lattice.hpp"
#include "ground_ray.hpp"

namespace khaoz::worlddata::tiles {

/// The highest walk surface over a point, even one below the terrain. A plane outside the document and a point 2^28
/// tiles from the origin find none, as a point beside every surface does. Only a failed read records an outcome.
[[nodiscard]] height_result sample_walk_surface(const fp::FpScope& scope, const version& snapshot,
                                                height_request request, product_outcome& outcome);

[[nodiscard]] height_result walk_height(const fp::FpScope& scope, const product_view& view, height_request request,
                                        product_outcome& outcome);

/// The nearest walk surface that a ray lands on from above. A plane outside the document, a level or rising ray, a
/// direction shorter than 1e-6, a negative or NaN limit and a ray that is not finite find none, as a ray past every
/// surface does. Only a failed read records an outcome.
[[nodiscard]] ray_hit raycast_walk_surface(const fp::FpScope& scope, const version& snapshot,
                                           const ray_request& request, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
