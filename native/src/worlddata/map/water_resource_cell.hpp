#pragma once

#include "scene_bounds.hpp"
#include "water_cell_plan.hpp"

#include "../common/sha256.hpp"
#include "water_region_builder.hpp"

#include <optional>
#include <string>
#include <vector>

namespace khaoz::worlddata::map {

struct water_resource_cell_key {
    std::string_view body;
    std::string_view space;
    std::string_view fragment;
    water_cell_address address;
    std::string_view policy;
};

struct water_cell_boundary {
    std::string_view owner;
    std::string_view role;
    std::string_view semantic_digest;
};

struct water_cell_fragment {
    std::string_view id;
    std::string_view space;
    const water_cell_boundary* lower;
    const water_cell_boundary* upper;
};

struct water_cell_region {
    water_region_kind kind;
    std::vector<surface_triangle> triangles;
    const water_cell_fragment* fragment = nullptr;
};

struct water_resource_cell {
    water_resource_cell_key key;
    float level;
    std::string_view medium;
    float wade_speed_scale;
    std::string_view material;
    std::vector<water_cell_region> regions;
    digest256 digest;
    scene_box bounds;
};

[[nodiscard]] std::string water_resource_identity(const fp::FpScope& scope, const water_resource_cell_key& key);
[[nodiscard]] digest256 water_resource_digest(const fp::FpScope& scope, const water_resource_cell& cell);
[[nodiscard]] bool water_cell_draws(const water_resource_cell& cell, const water_geometry::bounds& draw,
                                    water_pair_budget& pairs, scene_acquisition_admission::workspace& preparation);

} // namespace khaoz::worlddata::map
