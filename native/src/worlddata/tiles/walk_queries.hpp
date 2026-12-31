#pragma once

#include "ground_lattice.hpp"
#include "ground_ray.hpp"

#include <vector>

namespace khaoz::worlddata::tiles {

/// The tiles that can anchor a surface over a point, with both ends included.
struct walk_anchor_window {
    std::int32_t west, east, south, north;
};

[[nodiscard]] std::optional<walk_anchor_window> walk_window(const fp::FpScope& scope, const tile_geometry& geometry,
                                                            height_request request, std::int32_t reach);
[[nodiscard]] height_result walk_height_in_window(const fp::FpScope& scope, const product_view& view,
                                                  const walk_anchor_window& window, height_request request,
                                                  product_outcome& outcome);
[[nodiscard]] height_result walk_height_in_region(const fp::FpScope& scope, const product_view& view,
                                                  const region_block& region, const walk_anchor_window& window,
                                                  height_request request, product_outcome& outcome);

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

struct walk_ray_candidate {
    ray_hit hit;
    std::int64_t object_id;
    region_coord region;
    std::uint32_t object_slot, surface_slot;
};

[[nodiscard]] ray_hit walk_ray_first(const fp::FpScope& scope, const product_view& view, std::int32_t reach,
                                     const ray_request& request, product_outcome& outcome,
                                     const scene_pick_inputs* inputs = nullptr);

[[nodiscard]] std::vector<walk_ray_candidate> walk_ray_candidates(const fp::FpScope& scope, const product_view& view,
                                                                  std::int32_t reach, const ray_request& request,
                                                                  product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
