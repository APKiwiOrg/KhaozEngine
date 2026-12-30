#pragma once

#include "foliage.hpp"
#include "prefab_records.hpp"

#include "resource_pose.hpp"
#include "scene_shape_reach.hpp"

namespace khaoz::worlddata::map {

struct scene_box {
    double min_x;
    double min_y;
    double min_z;
    double max_x;
    double max_y;
    double max_z;
};

[[nodiscard]] scene_box scene_union(scene_box left, scene_box right) noexcept;

using scene_box_result = lattice_result<scene_box>;
using scene_child_box = lattice_result<std::optional<scene_box>>;

[[nodiscard]] scene_box_result scene_point(prefab_vector point, const effective_transform& pose) noexcept;
[[nodiscard]] scene_box_result scene_light(const prefab_light& light, const effective_transform& pose) noexcept;
[[nodiscard]] scene_box_result scene_rectangle(lattice_rect cells, const ground_frame& frame,
                                               const effective_transform& pose) noexcept;
[[nodiscard]] scene_box_result scene_domain(const water_domain& domain, const effective_transform& pose) noexcept;
[[nodiscard]] scene_child_box scene_child_bounds(const prefab_child& child, const effective_transform& pose,
                                                 scene_shape_reach& shapes, scene_scan& scan) noexcept;
[[nodiscard]] lattice_result<double> scene_foliage_radius(const foliage::layer& layer,
                                                          const asset_graph& assets) noexcept;
[[nodiscard]] scene_box_result scene_foliage_bounds(const foliage::layer& layer, foliage::coord chunk,
                                                    double radius) noexcept;

} // namespace khaoz::worlddata::map
