#pragma once

#include <cstdint>
#include <optional>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct prefab_vector {
    float x;
    float y;
    float z;
};

struct prefab_reference {
    std::string_view scope;
    std::string_view kind;
    std::string_view id;
};

struct prefab_roof_link {
    std::string_view id;
    prefab_reference roof;
    std::vector<prefab_reference> rooms;
    std::vector<prefab_reference> groups;
    float above_y;
};

struct prefab_roof_group {
    std::string_view id;
    std::vector<prefab_reference> rooms;
};

struct prefab_shadow_exclusion {
    std::string_view kind;
    std::optional<float> radius;
    std::optional<prefab_vector> min;
    std::optional<prefab_vector> max;
    std::optional<float> margin;
};

struct prefab_light {
    std::int32_t payload_version;
    std::string_view id;
    std::optional<prefab_reference> owner;
    prefab_vector position;
    prefab_vector colour;
    float intensity;
    float radius;
    bool cast_shadows;
    std::optional<prefab_shadow_exclusion> shadow_exclusion;
};

struct prefab_marker_binding {
    std::string_view kind;
    std::string_view id;
    float reference_y;
    float search_below;
    float search_above;
};

struct prefab_marker {
    std::int32_t payload_version;
    std::string_view id;
    std::string_view name;
    prefab_vector position;
    float yaw_radians;
    std::string_view role;
    bool enabled;
    std::vector<std::string_view> tags;
    std::optional<std::string_view> height_mode;
    std::optional<prefab_marker_binding> support_binding;
    std::optional<std::string_view> archetype_id;
};

struct prefab_storey {
    std::int32_t payload_version;
    std::string_view id;
    std::string_view name;
    std::optional<std::string_view> instance_id;
};

} // namespace khaoz::worlddata::map
