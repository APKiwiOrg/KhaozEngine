#pragma once

#include "khaoz/khaoz_tiles.h"

#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::json {
class node;
}

namespace khaoz::worlddata::tiles {

enum class manifest_input_tag : std::uint8_t { original = 0, migrated_original = 1, managed_rows = 2 };

struct manifest_input {
    manifest_input_tag tag;
    std::string_view utf8;
    std::string_view source_name;
    bool disk_limits = false;
};

enum class manifest_cause : std::uint8_t {
    none,
    json,
    foliage,
    clearance,
    argument_null,
    format,
    file_not_found = KHAOZ_TILES_INNER_FILE_NOT_FOUND,
    directory_not_found = KHAOZ_TILES_INNER_DIRECTORY_NOT_FOUND,
    access_denied = KHAOZ_TILES_INNER_ACCESS_DENIED,
    io = KHAOZ_TILES_INNER_IO,
    end_of_stream = KHAOZ_TILES_INNER_END_OF_STREAM
};

struct schema_finding {
    std::string instance_location;
    std::string keyword;
    std::optional<std::string> property_name;
};

struct refusal_detail {
    enum class untyped_failure : std::uint8_t {
        none,
        duplicate_root_key,
        unicode_decode = 3,
        argument_null = 4,
        null_reference = 5,
        invalid_operation = 6,
        argument_out_of_range = KHAOZ_TILES_ARGUMENT_OUT_OF_RANGE
    };

    std::optional<khaoz_tiles_refusal_reason> reason;
    std::optional<khaoz_tiles_admission_reason> admission_reason;
    std::optional<khaoz_tiles_write_reason> write_reason;
    std::optional<std::string> source_name;
    std::optional<std::string> field;
    std::optional<std::int32_t> format_version;
    std::optional<std::int32_t> supported_format_version;
    std::optional<std::int32_t> migration_from, migration_to;
    std::optional<std::int64_t> limit, actual, file_system_error;
    std::optional<std::int32_t> plane_count;
    std::optional<float> tile_size;
    untyped_failure untyped = untyped_failure::none;

    manifest_cause cause = manifest_cause::none;
    std::optional<std::uint32_t> inner_reason;
    std::optional<std::string> param_name;
    std::optional<std::int32_t> rx, rz, plane;
    std::optional<std::string> layer_id, archetype_id;
    std::optional<std::int32_t> layer_index, width, height, maximum_sample_count, actual_count, expected_count;
    std::optional<std::int64_t> sample_count, foliage_expected_count;
    std::optional<float> origin_x, origin_z, cell_size, spacing, scale_min, scale_max, root_offset, door_clearance,
        edge_fade;
    std::optional<std::int32_t> archetype_count, archetype_index;
    std::optional<float> weight, total_weight;
    std::optional<std::uint16_t> material_id;
    std::optional<std::string> mesh_root, waiver_tag, rule_name, tag;
    std::optional<float> minimum, maximum, tolerance;
    std::optional<std::int32_t> rule_count, rule_index, tag_count, tag_index;

    std::optional<std::string> actual_hash, expected_hash, marker_name, layer_name;
    std::optional<bool> disk_region_comparable, disk_other_manifest;
    std::vector<khaoz_tiles_region_coord> disk_added_regions, disk_removed_regions, disk_changed_regions;
    std::optional<std::string> prefab_name;
    std::optional<std::u16string> expected_hash_units;
    std::optional<std::int32_t> actual_rx, actual_rz, actual_plane_count, expected_plane_count;
    std::optional<std::int64_t> object_id;
    std::optional<std::int32_t> tile_x, tile_z, tile_plane, actual_byte_count, expected_byte_count;

    std::vector<std::string> schema_fields;
    std::vector<schema_finding> schema_findings;
    std::optional<std::string> first_source_name, material_name, min_field, max_field, companion_material_name;
    std::optional<std::int32_t> collision_kind, surface_index, collision_box_index;
    std::optional<std::uint16_t> companion_material_id;
    std::optional<float> value, from_degrees, to_degrees;
    std::optional<bool> from_is_default, to_is_default;

    void set(manifest_input input, khaoz_tiles_refusal_reason code,
             std::optional<std::string_view> path = std::nullopt);
};

[[nodiscard]] bool is_manifest_file_input(manifest_input_tag tag) noexcept;
[[nodiscard]] bool admit_manifest_root(manifest_input input, json::node root, refusal_detail& refusal);

} // namespace khaoz::worlddata::tiles
