#pragma once

#include "composed_source.hpp"
#include "scene_bounds.hpp"

#include <optional>
#include <span>
#include <string_view>

namespace khaoz::worlddata::map {

struct prefab_surface;
struct prefab_surface_child;

struct paint_dependency {
    std::string_view id;
    lattice_unit cell;
    std::optional<effective_transform> pose;
};

struct paint_search {
    scene_box box;
    searched_floor distance;
    /// Whether the paint itself is turned.
    bool turned;
};

[[nodiscard]] std::string_view painted_floor_of(const prefab_surface& surface) noexcept;
[[nodiscard]] double cell_metres(const fp::FpScope& scope, lattice_unit cell);
[[nodiscard]] double painted_cell_metres(const fp::FpScope& scope, const paint_dependency& target);
[[nodiscard]] searched_floor floor_search_distance(const fp::FpScope& scope, lattice_unit cell,
                                                   std::span<const lattice_address> corners,
                                                   const std::optional<effective_transform>& pose);

[[nodiscard]] scene_box widen_floor_search(const fp::FpScope& scope, scene_box box, searched_floor floor,
                                           double painted_cell = 0) noexcept;
[[nodiscard]] paint_search paint_search_of(const fp::FpScope& scope, const prefab_surface_child& surface,
                                           const effective_transform& pose, const scene_box& box);

} // namespace khaoz::worlddata::map
