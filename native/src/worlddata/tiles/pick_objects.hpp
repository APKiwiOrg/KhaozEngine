#pragma once

#include <khaoz/khaoz_tiles.h>

#include "ground_ray.hpp"

#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::worlddata::tiles {

/// What a search found, with the box of each archetype at its place. No candidate names a place past the boxes.
struct pick_object_scene {
    std::span<const khaoz_tiles_pick_object_slot> candidates;
    std::span<const khaoz_tiles_pick_box> boxes;
};

struct object_pick_hit {
    std::int64_t id;
    region_coord region;
    std::uint32_t candidate;
    float distance;
    bool starts_inside;
};

/// Writes the candidates that fit and answers how many there are. Archetypes get their places as the search meets them.
[[nodiscard]] std::size_t pick_object_candidates(const fp::FpScope& scope, const product_view& view,
                                                 const ray_request& ray,
                                                 std::span<khaoz_tiles_pick_object_slot> candidates,
                                                 product_outcome& outcome);

[[nodiscard]] std::vector<object_pick_hit> pick_objects(const fp::FpScope& scope, const product_view& view,
                                                        const ray_request& ray, const khaoz_tiles_pick_cut* cut,
                                                        const pick_object_scene& scene, product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
