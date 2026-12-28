#pragma once

#include "building_records.hpp"
#include "resource_transforms.hpp"
#include "surface_patch.hpp"

namespace khaoz::worlddata::map {

struct prefab_child_key {
    std::string_view kind = "Placement";
    std::string_view key;
};

struct prefab_transform {
    prefab_vector position;
    float yaw_radians;
    float scale;
};

struct prefab_binding {
    prefab_child_key child;
    std::string_view world_id;
    std::optional<std::int64_t> numeric_id;
    bool removed;
};

struct prefab_bindings {
    std::vector<prefab_binding> entries;
};

struct prefab_binding_transfer {
    std::string_view instance_id;
    prefab_binding binding;
    bool retired;
};

struct prefab_attachment_child {
    prefab_child_key local_child;
    std::string_view world_id;
    std::optional<patch_key_view> anchor;
    effective_transform owner_local_pose;
    std::string_view source_digest;
};

struct prefab_attachment_transfer {
    std::string_view placement_id;
    std::string_view resource_id;
    std::string_view resource_sha256;
    std::string_view kind;
    std::vector<prefab_attachment_child> children;
    bool retired;
};

struct prefab_placement_binding {
    std::string_view kind;
    std::optional<std::string_view> surface_id;
    std::optional<std::string_view> space_id;
    std::optional<float> reference_y;
    std::optional<float> search_below;
    std::optional<float> search_above;
};

struct prefab_placement {
    std::string_view id;
    std::string_view kind;
    float x;
    float z;
    std::optional<float> y;
    float yaw;
    float scale;
    std::vector<std::string_view> tags;
    std::optional<prefab_placement_binding> support_binding;
    std::optional<std::int64_t> numeric_id;
    std::optional<std::string_view> asset_id;
    std::optional<std::string_view> display_name;
};

struct prefab_frame {
    lattice_unit cell_unit;
    lattice_unit height_unit;
    std::string_view row_direction;
    std::string_view datum;
};

struct prefab_indoor_span {
    std::string_view id;
    record_ref parent_space;
    std::int32_t lower_offset_units;
    std::int32_t upper_offset_units;
    std::vector<std::string_view> domain_tags;
};

struct prefab_surface {
    std::string_view id;
    prefab_frame frame;
    std::string_view role;
    std::string_view presence_policy;
    std::optional<std::string_view> paint_target_surface_id;
    std::optional<prefab_indoor_span> indoor_span;
    std::string_view semantic_sha256;
    std::int32_t paint_priority;
};

struct prefab_surface_child {
    prefab_surface surface;
    std::vector<surface_patch> patches;
};

struct prefab_record_child {
    surface_patch envelope;
    patch_key_view anchor;
};

struct prefab_medium_child {
    std::unique_ptr<const root_block> water;
};

struct prefab_water_child {
    std::unique_ptr<const root_block> water;
};

struct prefab_reference_slot {
    std::string_view path;
    prefab_reference target;
};

using prefab_child_value =
    std::variant<prefab_placement, prefab_surface_child, prefab_record_child, std::string_view, prefab_medium_child,
                 prefab_water_child, prefab_light, prefab_marker, prefab_roof_link, prefab_roof_group>;

struct prefab_child {
    prefab_child_key key;
    prefab_child_value value;
    prefab_transform local_transform;
    std::vector<prefab_reference_slot> references;
    std::string_view payload_kind;
};

struct prefab_override;

struct prefab_remove_override {
    std::unique_ptr<const prefab_override> previous;
};

struct prefab_replace_override {
    std::unique_ptr<const prefab_child> value;
};

struct prefab_add_override {
    std::unique_ptr<const prefab_child> value;
};

struct prefab_placement_override {
    std::optional<prefab_transform> transform;
    std::optional<std::string_view> asset_id;
    std::optional<std::vector<std::string_view>> tags;
};

using prefab_override_value = std::variant<prefab_remove_override, prefab_replace_override, prefab_add_override,
                                           prefab_transform, prefab_placement_override>;

struct prefab_override {
    prefab_child_key child;
    prefab_override_value value;
};

struct prefab_instance {
    std::string_view id;
    std::string_view resource_id;
    std::string_view resource_sha256;
    prefab_transform transform;
    std::optional<record_ref> parent_space;
    prefab_bindings bindings;
    std::vector<prefab_override> overrides;
    bool removed;
    bool unpacked;
};

struct prefab_set_records {
    std::int32_t payload_version;
    std::int32_t expansion_version;
    std::vector<prefab_instance> instances;
    std::vector<prefab_binding_transfer> transfers;
    std::vector<prefab_attachment_transfer> attachments;
};

} // namespace khaoz::worlddata::map
