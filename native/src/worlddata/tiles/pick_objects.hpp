#pragma once

#include "ground_ray.hpp"
#include "pick_inputs.hpp"

#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::worlddata::tiles {

struct pick_object_slot {
    region_coord region;
    std::uint32_t slot;
    std::int64_t id;
};

struct pick_object_box {
    pick_object_slot source;
    vec3 low, high;
    bool cut;
};

struct object_pick_hit {
    std::int64_t id;
    float distance;
    bool starts_inside;
};

[[nodiscard]] std::vector<pick_object_slot> pick_object_candidates(const fp::FpScope& scope, const product_view& view,
                                                                   const ray_request& ray, product_outcome& outcome);

[[nodiscard]] std::vector<object_pick_hit> pick_objects(const fp::FpScope& scope, const product_view& view,
                                                        const ray_request& ray, const scene_pick_inputs& inputs,
                                                        bool gameplay, std::span<const pick_object_box> boxes,
                                                        product_outcome& outcome);

} // namespace khaoz::worlddata::tiles
