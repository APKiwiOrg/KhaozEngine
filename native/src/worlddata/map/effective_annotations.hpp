#pragma once

#include "building_records.hpp"
#include "effective_children.hpp"
#include "exact_value.hpp"
#include "water_block.hpp"

namespace khaoz::worlddata::map {

struct effective_water_corners {
    std::string_view id;
    std::vector<exact_point> points;
};

struct effective_annotation_water {
    std::vector<water_medium> media;
    std::vector<water_body> bodies;
    std::vector<effective_water_corners> corners;
};

struct effective_annotation_light {
    prefab_light value;
    exact_point point;
};

struct effective_annotation_geometry {
    std::optional<effective_annotation_water> water;
    std::vector<effective_annotation_light> lights;
};

struct effective_authored_water {
    std::span<const water_medium> media;
    std::span<const water_body> bodies;
};

struct effective_annotation_geometry_input {
    std::optional<effective_authored_water> water;
    std::span<const prefab_light> lights;
    std::span<const effective_child> children;
    std::span<const standalone_transform> transforms;
};

using effective_annotation_geometry_result = std::variant<effective_annotation_geometry, refusal>;

/// Builds water and lights over the admitted rows whose immutable backing the product retains.
[[nodiscard]] effective_annotation_geometry_result
build_effective_annotation_geometry(const effective_annotation_geometry_input& input) noexcept;

} // namespace khaoz::worlddata::map
