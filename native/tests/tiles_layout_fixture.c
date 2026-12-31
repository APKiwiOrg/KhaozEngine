#include "khaoz/khaoz_abi_version.h"
#include "khaoz/khaoz_tiles.h"

#include <stddef.h>

#define CHECK_LAYOUT(type, size, alignment)                                                                            \
    _Static_assert(sizeof(type) == (size) && _Alignof(type) == (alignment), #type " layout")
#define CHECK_OFFSET(type, member, offset) _Static_assert(offsetof(type, member) == (offset), #member " offset")

CHECK_LAYOUT(khaoz_tiles_byte_view, 24, 8);
CHECK_OFFSET(khaoz_tiles_byte_view, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_byte_view, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_byte_view, bytes, 8);
CHECK_OFFSET(khaoz_tiles_byte_view, count, 16);
CHECK_OFFSET(khaoz_tiles_byte_view, reserved, 20);
CHECK_LAYOUT(khaoz_tiles_text_view, 16, 8);
CHECK_OFFSET(khaoz_tiles_text_view, units, 0);
CHECK_OFFSET(khaoz_tiles_text_view, count, 8);
CHECK_OFFSET(khaoz_tiles_text_view, present, 12);
CHECK_OFFSET(khaoz_tiles_text_view, reserved, 13);
CHECK_LAYOUT(khaoz_tiles_plane_blocks, 48, 8);
CHECK_OFFSET(khaoz_tiles_plane_blocks, layers, 0);
CHECK_LAYOUT(khaoz_tiles_region_blocks, 56, 8);
CHECK_OFFSET(khaoz_tiles_region_blocks, rx, 0);
CHECK_OFFSET(khaoz_tiles_region_blocks, rz, 4);
CHECK_OFFSET(khaoz_tiles_region_blocks, state, 8);
CHECK_OFFSET(khaoz_tiles_region_blocks, cause, 9);
CHECK_OFFSET(khaoz_tiles_region_blocks, arrived, 10);
CHECK_OFFSET(khaoz_tiles_region_blocks, reserved, 11);
CHECK_OFFSET(khaoz_tiles_region_blocks, plane_count, 12);
CHECK_OFFSET(khaoz_tiles_region_blocks, planes, 16);
CHECK_OFFSET(khaoz_tiles_region_blocks, objects, 24);
CHECK_OFFSET(khaoz_tiles_region_blocks, markers, 32);
CHECK_OFFSET(khaoz_tiles_region_blocks, hash, 40);
CHECK_LAYOUT(khaoz_tiles_world_header, 64, 8);
CHECK_OFFSET(khaoz_tiles_world_header, id, 0);
CHECK_OFFSET(khaoz_tiles_world_header, display_name, 16);
CHECK_OFFSET(khaoz_tiles_world_header, catalog_paths, 32);
CHECK_OFFSET(khaoz_tiles_world_header, next_object_id, 40);
CHECK_OFFSET(khaoz_tiles_world_header, catalog_path_count, 48);
CHECK_OFFSET(khaoz_tiles_world_header, plane_count, 52);
CHECK_OFFSET(khaoz_tiles_world_header, tile_size, 56);
CHECK_OFFSET(khaoz_tiles_world_header, plane_height, 60);
CHECK_LAYOUT(khaoz_tiles_handover, 80, 8);
CHECK_OFFSET(khaoz_tiles_handover, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_handover, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_handover, lineage, 8);
CHECK_OFFSET(khaoz_tiles_handover, base, 16);
CHECK_OFFSET(khaoz_tiles_handover, header, 24);
CHECK_OFFSET(khaoz_tiles_handover, foliage, 32);
CHECK_OFFSET(khaoz_tiles_handover, clearance, 40);
CHECK_OFFSET(khaoz_tiles_handover, index, 48);
CHECK_OFFSET(khaoz_tiles_handover, catalogs, 56);
CHECK_OFFSET(khaoz_tiles_handover, regions, 64);
CHECK_OFFSET(khaoz_tiles_handover, region_count, 72);
CHECK_OFFSET(khaoz_tiles_handover, loaded_count, 76);
_Static_assert(KHAOZ_TILES_REGION_GONE == 0 && KHAOZ_TILES_REGION_LOADED == 1 && KHAOZ_TILES_REGION_KNOWN == 2,
               "hand-over region states");
CHECK_LAYOUT(khaoz_tiles_digest256, 32, 1);
CHECK_OFFSET(khaoz_tiles_digest256, bytes, 0);
CHECK_LAYOUT(khaoz_tiles_refusal, 48, 8);
CHECK_OFFSET(khaoz_tiles_refusal, present, 0);
CHECK_OFFSET(khaoz_tiles_refusal, family, 1);
CHECK_OFFSET(khaoz_tiles_refusal, has_reason, 2);
CHECK_OFFSET(khaoz_tiles_refusal, reserved, 3);
CHECK_OFFSET(khaoz_tiles_refusal, reason, 4);
CHECK_OFFSET(khaoz_tiles_refusal, scalar_presence, 8);
CHECK_OFFSET(khaoz_tiles_refusal, rx, 16);
CHECK_OFFSET(khaoz_tiles_refusal, rz, 20);
CHECK_OFFSET(khaoz_tiles_refusal, plane, 24);
CHECK_OFFSET(khaoz_tiles_refusal, reserved2, 28);
CHECK_OFFSET(khaoz_tiles_refusal, object_id, 32);
CHECK_OFFSET(khaoz_tiles_refusal, detail, 40);

CHECK_LAYOUT(khaoz_tiles_catalog_source, 40, 8);
CHECK_OFFSET(khaoz_tiles_catalog_source, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_catalog_source, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_catalog_source, name, 8);
CHECK_OFFSET(khaoz_tiles_catalog_source, bytes, 16);
CHECK_OFFSET(khaoz_tiles_catalog_source, name_bytes, 24);
CHECK_OFFSET(khaoz_tiles_catalog_source, count, 28);
CHECK_OFFSET(khaoz_tiles_catalog_source, is_file, 32);
CHECK_OFFSET(khaoz_tiles_catalog_source, reserved, 36);
CHECK_LAYOUT(khaoz_tiles_catalog_buffers, 24, 8);
CHECK_OFFSET(khaoz_tiles_catalog_buffers, materials, 0);
CHECK_OFFSET(khaoz_tiles_catalog_buffers, archetypes, 8);
CHECK_OFFSET(khaoz_tiles_catalog_buffers, material_capacity, 16);
CHECK_OFFSET(khaoz_tiles_catalog_buffers, archetype_capacity, 20);
CHECK_LAYOUT(khaoz_tiles_catalog_counts, 32, 8);
CHECK_OFFSET(khaoz_tiles_catalog_counts, lineage, 0);
CHECK_OFFSET(khaoz_tiles_catalog_counts, binding, 8);
CHECK_OFFSET(khaoz_tiles_catalog_counts, materials_written, 16);
CHECK_OFFSET(khaoz_tiles_catalog_counts, materials_required, 20);
CHECK_OFFSET(khaoz_tiles_catalog_counts, archetypes_written, 24);
CHECK_OFFSET(khaoz_tiles_catalog_counts, archetypes_required, 28);
CHECK_LAYOUT(khaoz_tiles_region_coord, 8, 4);
CHECK_OFFSET(khaoz_tiles_region_coord, rx, 0);
CHECK_OFFSET(khaoz_tiles_region_coord, rz, 4);
CHECK_LAYOUT(khaoz_tiles_hash_case, 32, 8);
CHECK_OFFSET(khaoz_tiles_hash_case, key, 0);
CHECK_OFFSET(khaoz_tiles_hash_case, raw, 8);
CHECK_OFFSET(khaoz_tiles_hash_case, lower, 16);
CHECK_OFFSET(khaoz_tiles_hash_case, count, 24);
CHECK_OFFSET(khaoz_tiles_hash_case, present, 28);
_Static_assert(KHAOZ_TILES_IDENTITY_WORLD == 1 && KHAOZ_TILES_IDENTITY_CATALOGS == 2 &&
                   KHAOZ_TILES_IDENTITY_COMBINED == 3,
               "identity kinds");
CHECK_LAYOUT(khaoz_tiles_manifest_desc, 40, 8);
CHECK_OFFSET(khaoz_tiles_manifest_desc, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_manifest_desc, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_manifest_desc, path, 8);
CHECK_OFFSET(khaoz_tiles_manifest_desc, bytes, 16);
CHECK_OFFSET(khaoz_tiles_manifest_desc, path_bytes, 24);
CHECK_OFFSET(khaoz_tiles_manifest_desc, count, 28);
CHECK_OFFSET(khaoz_tiles_manifest_desc, tag, 32);
CHECK_OFFSET(khaoz_tiles_manifest_desc, reserved, 36);
CHECK_LAYOUT(khaoz_tiles_region_input, 40, 8);
CHECK_OFFSET(khaoz_tiles_region_input, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_region_input, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_region_input, path, 8);
CHECK_OFFSET(khaoz_tiles_region_input, bytes, 16);
CHECK_OFFSET(khaoz_tiles_region_input, path_bytes, 24);
CHECK_OFFSET(khaoz_tiles_region_input, count, 28);
CHECK_OFFSET(khaoz_tiles_region_input, requested, 32);
CHECK_LAYOUT(khaoz_tiles_manifest_buffers, 24, 8);
CHECK_OFFSET(khaoz_tiles_manifest_buffers, rows, 0);
CHECK_OFFSET(khaoz_tiles_manifest_buffers, loaded, 8);
CHECK_OFFSET(khaoz_tiles_manifest_buffers, row_capacity, 16);
CHECK_OFFSET(khaoz_tiles_manifest_buffers, loaded_capacity, 20);
CHECK_LAYOUT(khaoz_tiles_manifest_counts, 24, 8);
CHECK_LAYOUT(khaoz_tiles_file_path, 24, 8);
CHECK_OFFSET(khaoz_tiles_file_path, path, 8);
_Static_assert(_Generic(&khaoz_tiles_save_prefab,
                   khaoz_status(KHAOZ_CALL*)(const khaoz_tiles_file_path*, const khaoz_tiles_byte_view*,
                                             khaoz_tiles_save_reply*): 1,
                   default: 0),
               "prefab save signature");
_Static_assert(_Generic(&khaoz_tiles_hash_region_blocks,
                   khaoz_status(KHAOZ_CALL*)(const khaoz_tiles_region_blocks*, khaoz_tiles_digest256*,
                                             khaoz_tiles_refusal*): 1,
                   default: 0),
               "region hash signature");
CHECK_LAYOUT(khaoz_tiles_folder_id, 24, 8);
CHECK_LAYOUT(khaoz_tiles_file_revision, 40, 4);
CHECK_OFFSET(khaoz_tiles_file_revision, state, 32);
CHECK_LAYOUT(khaoz_tiles_save_version_input, 136, 8);
CHECK_OFFSET(khaoz_tiles_save_version_input, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_save_version_input, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_save_version_input, lease, 8);
CHECK_OFFSET(khaoz_tiles_save_version_input, expected_lineage, 16);
CHECK_OFFSET(khaoz_tiles_save_version_input, baseline, 24);
CHECK_OFFSET(khaoz_tiles_save_version_input, uncertain, 64);
CHECK_OFFSET(khaoz_tiles_save_version_input, baseline_world, 104);
CHECK_OFFSET(khaoz_tiles_save_version_input, uncertain_world, 112);
CHECK_OFFSET(khaoz_tiles_save_version_input, changed, 120);
CHECK_OFFSET(khaoz_tiles_save_version_input, changed_count, 128);
CHECK_OFFSET(khaoz_tiles_save_version_input, flags, 132);
CHECK_LAYOUT(khaoz_tiles_save_prepared, 104, 8);
CHECK_OFFSET(khaoz_tiles_save_prepared, plan, 0);
CHECK_OFFSET(khaoz_tiles_save_prepared, next_world, 8);
CHECK_OFFSET(khaoz_tiles_save_prepared, previous_world, 16);
CHECK_OFFSET(khaoz_tiles_save_prepared, next_revision, 24);
CHECK_OFFSET(khaoz_tiles_save_prepared, previous_revision, 64);
CHECK_LAYOUT(khaoz_tiles_save_reply, 64, 8);
CHECK_OFFSET(khaoz_tiles_save_reply, outcome, 0);
CHECK_OFFSET(khaoz_tiles_save_reply, promoted, 4);
CHECK_OFFSET(khaoz_tiles_save_reply, removed, 8);
CHECK_OFFSET(khaoz_tiles_save_reply, leftover, 12);
CHECK_OFFSET(khaoz_tiles_save_reply, refusal, 16);
CHECK_LAYOUT(khaoz_tiles_file_world_info, 72, 8);
CHECK_OFFSET(khaoz_tiles_file_world_info, revision, 24);
CHECK_OFFSET(khaoz_tiles_file_world_info, region_count, 64);
CHECK_LAYOUT(khaoz_tiles_shared_block, 32, 8);
CHECK_OFFSET(khaoz_tiles_shared_block, address, 8);
CHECK_OFFSET(khaoz_tiles_shared_block, kind, 16);
CHECK_OFFSET(khaoz_tiles_shared_block, text_units, 24);
CHECK_LAYOUT(khaoz_tiles_shared_plane, 192, 8);
CHECK_LAYOUT(khaoz_tiles_shared_region, 72, 8);
CHECK_OFFSET(khaoz_tiles_shared_region, objects, 8);
CHECK_OFFSET(khaoz_tiles_shared_region, markers, 40);
CHECK_OFFSET(khaoz_tiles_manifest_counts, lineage, 0);
CHECK_OFFSET(khaoz_tiles_manifest_counts, rows_written, 8);
CHECK_OFFSET(khaoz_tiles_manifest_counts, rows_required, 12);
CHECK_OFFSET(khaoz_tiles_manifest_counts, loaded_written, 16);
CHECK_OFFSET(khaoz_tiles_manifest_counts, loaded_required, 20);
CHECK_LAYOUT(khaoz_tiles_region_buffers, 24, 8);
CHECK_OFFSET(khaoz_tiles_region_buffers, rows, 0);
CHECK_OFFSET(khaoz_tiles_region_buffers, hash, 8);
CHECK_OFFSET(khaoz_tiles_region_buffers, row_capacity, 16);
CHECK_OFFSET(khaoz_tiles_region_buffers, hash_capacity, 20);
CHECK_LAYOUT(khaoz_tiles_region_counts, 48, 8);
CHECK_OFFSET(khaoz_tiles_region_counts, lineage, 0);
CHECK_OFFSET(khaoz_tiles_region_counts, revision, 8);
CHECK_OFFSET(khaoz_tiles_region_counts, key, 16);
CHECK_OFFSET(khaoz_tiles_region_counts, rows_written, 24);
CHECK_OFFSET(khaoz_tiles_region_counts, rows_required, 28);
CHECK_OFFSET(khaoz_tiles_region_counts, hash_written, 32);
CHECK_OFFSET(khaoz_tiles_region_counts, hash_required, 36);
CHECK_OFFSET(khaoz_tiles_region_counts, canonical_valid, 40);
CHECK_OFFSET(khaoz_tiles_region_counts, verified_original, 44);

_Static_assert(KHAOZ_TILES_ORIGINAL == 0 && KHAOZ_TILES_MIGRATED_ORIGINAL == 1, "manifest tags");
_Static_assert(KHAOZ_TILES_DUPLICATE_ROOT == 1 && KHAOZ_TILES_UNICODE_DECODE == 3 && KHAOZ_TILES_ARGUMENT_NULL == 4 &&
                   KHAOZ_TILES_NULL_REFERENCE == 5 && KHAOZ_TILES_INVALID_OPERATION == 6,
               "input failure tags");
CHECK_LAYOUT(khaoz_tiles_read_context, 24, 8);
CHECK_OFFSET(khaoz_tiles_read_context, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_read_context, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_read_context, expected_lineage, 8);
CHECK_OFFSET(khaoz_tiles_read_context, expected_binding, 16);
CHECK_LAYOUT(khaoz_tiles_layer_counts, 24, 8);
CHECK_OFFSET(khaoz_tiles_layer_counts, buffers, 0);
CHECK_OFFSET(khaoz_tiles_layer_counts, bytes, 8);
CHECK_OFFSET(khaoz_tiles_layer_counts, holders, 16);
CHECK_LAYOUT(khaoz_tiles_text_place, 8, 4);
CHECK_OFFSET(khaoz_tiles_text_place, offset, 0);
CHECK_OFFSET(khaoz_tiles_text_place, length, 4);
CHECK_LAYOUT(khaoz_tiles_object_slot, 40, 8);
CHECK_OFFSET(khaoz_tiles_object_slot, id, 0);
CHECK_OFFSET(khaoz_tiles_object_slot, x, 8);
CHECK_OFFSET(khaoz_tiles_object_slot, z, 12);
CHECK_OFFSET(khaoz_tiles_object_slot, plane, 16);
CHECK_OFFSET(khaoz_tiles_object_slot, rotation, 20);
CHECK_OFFSET(khaoz_tiles_object_slot, archetype, 24);
CHECK_OFFSET(khaoz_tiles_object_slot, tags, 32);
CHECK_LAYOUT(khaoz_tiles_marker_slot, 28, 4);
CHECK_OFFSET(khaoz_tiles_marker_slot, x, 0);
CHECK_OFFSET(khaoz_tiles_marker_slot, z, 4);
CHECK_OFFSET(khaoz_tiles_marker_slot, plane, 8);
CHECK_OFFSET(khaoz_tiles_marker_slot, name, 12);
CHECK_OFFSET(khaoz_tiles_marker_slot, tags, 20);
CHECK_LAYOUT(khaoz_tiles_publication_info, 32, 8);
CHECK_OFFSET(khaoz_tiles_publication_info, lineage, 0);
CHECK_OFFSET(khaoz_tiles_publication_info, generation, 8);
CHECK_OFFSET(khaoz_tiles_publication_info, binding, 16);
CHECK_OFFSET(khaoz_tiles_publication_info, selection, 24);
CHECK_OFFSET(khaoz_tiles_publication_info, reserved, 28);
CHECK_LAYOUT(khaoz_tiles_requirement, 48, 8);
CHECK_OFFSET(khaoz_tiles_requirement, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_requirement, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_requirement, context, 8);
CHECK_OFFSET(khaoz_tiles_requirement, rx, 32);
CHECK_OFFSET(khaoz_tiles_requirement, rz, 36);
CHECK_OFFSET(khaoz_tiles_requirement, plane, 40);
CHECK_OFFSET(khaoz_tiles_requirement, operation, 44);
CHECK_OFFSET(khaoz_tiles_requirement, layers, 45);
CHECK_OFFSET(khaoz_tiles_requirement, objects, 46);
CHECK_OFFSET(khaoz_tiles_requirement, markers, 47);
CHECK_LAYOUT(khaoz_tiles_admission_result, 16, 8);
CHECK_OFFSET(khaoz_tiles_admission_result, generation, 0);
CHECK_OFFSET(khaoz_tiles_admission_result, membership, 8);
CHECK_OFFSET(khaoz_tiles_admission_result, admitted, 12);
CHECK_OFFSET(khaoz_tiles_admission_result, canonical_valid, 13);
CHECK_OFFSET(khaoz_tiles_admission_result, reserved, 14);
CHECK_LAYOUT(khaoz_tiles_product_outcome, 24, 4);
CHECK_OFFSET(khaoz_tiles_product_outcome, kind, 0);
CHECK_OFFSET(khaoz_tiles_product_outcome, parameter, 1);
CHECK_OFFSET(khaoz_tiles_product_outcome, field, 2);
CHECK_OFFSET(khaoz_tiles_product_outcome, reserved, 3);
CHECK_OFFSET(khaoz_tiles_product_outcome, presence, 4);
CHECK_OFFSET(khaoz_tiles_product_outcome, rx, 8);
CHECK_OFFSET(khaoz_tiles_product_outcome, rz, 12);
CHECK_OFFSET(khaoz_tiles_product_outcome, plane, 16);
CHECK_OFFSET(khaoz_tiles_product_outcome, index, 20);
CHECK_LAYOUT(khaoz_tiles_tile_coord, 12, 4);
CHECK_OFFSET(khaoz_tiles_tile_coord, x, 0);
CHECK_OFFSET(khaoz_tiles_tile_coord, z, 4);
CHECK_OFFSET(khaoz_tiles_tile_coord, plane, 8);
CHECK_LAYOUT(khaoz_tiles_corner_sample, 24, 4);
CHECK_OFFSET(khaoz_tiles_corner_sample, height_cm, 0);
CHECK_OFFSET(khaoz_tiles_corner_sample, source_cm, 2);
CHECK_OFFSET(khaoz_tiles_corner_sample, height_metres, 4);
CHECK_OFFSET(khaoz_tiles_corner_sample, owner, 8);
CHECK_OFFSET(khaoz_tiles_corner_sample, source_plane, 16);
CHECK_OFFSET(khaoz_tiles_corner_sample, has_owner, 20);
CHECK_OFFSET(khaoz_tiles_corner_sample, authored, 21);
CHECK_OFFSET(khaoz_tiles_corner_sample, reserved, 22);
CHECK_LAYOUT(khaoz_tiles_corner_result, 92, 4);
CHECK_OFFSET(khaoz_tiles_corner_result, legacy, 0);
CHECK_OFFSET(khaoz_tiles_corner_result, strict, 24);
CHECK_OFFSET(khaoz_tiles_corner_result, inspected, 48);
CHECK_OFFSET(khaoz_tiles_corner_result, blocking_owner, 80);
CHECK_OFFSET(khaoz_tiles_corner_result, inspected_count, 88);
CHECK_OFFSET(khaoz_tiles_corner_result, availability, 89);
CHECK_OFFSET(khaoz_tiles_corner_result, reserved, 90);
CHECK_LAYOUT(khaoz_tiles_height_request, 20, 4);
CHECK_OFFSET(khaoz_tiles_height_request, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_height_request, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_height_request, world_x, 8);
CHECK_OFFSET(khaoz_tiles_height_request, world_z, 12);
CHECK_OFFSET(khaoz_tiles_height_request, plane, 16);
CHECK_LAYOUT(khaoz_tiles_height_result, 8, 4);
CHECK_OFFSET(khaoz_tiles_height_result, height_metres, 0);
CHECK_OFFSET(khaoz_tiles_height_result, found, 4);
CHECK_OFFSET(khaoz_tiles_height_result, reserved, 5);
CHECK_LAYOUT(khaoz_tiles_vec3, 12, 4);
CHECK_OFFSET(khaoz_tiles_vec3, x, 0);
CHECK_OFFSET(khaoz_tiles_vec3, y, 4);
CHECK_OFFSET(khaoz_tiles_vec3, z, 8);
CHECK_LAYOUT(khaoz_tiles_ray_request, 40, 4);
CHECK_OFFSET(khaoz_tiles_ray_request, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_ray_request, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_ray_request, plane, 8);
CHECK_OFFSET(khaoz_tiles_ray_request, origin, 12);
CHECK_OFFSET(khaoz_tiles_ray_request, direction, 24);
CHECK_OFFSET(khaoz_tiles_ray_request, max_metres, 36);
CHECK_LAYOUT(khaoz_tiles_ray_hit, 32, 4);
CHECK_OFFSET(khaoz_tiles_ray_hit, tile, 0);
CHECK_OFFSET(khaoz_tiles_ray_hit, point, 12);
CHECK_OFFSET(khaoz_tiles_ray_hit, distance_metres, 24);
CHECK_OFFSET(khaoz_tiles_ray_hit, found, 28);
CHECK_OFFSET(khaoz_tiles_ray_hit, reserved, 29);
CHECK_LAYOUT(khaoz_tiles_corner_range, 28, 4);
CHECK_OFFSET(khaoz_tiles_corner_range, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_corner_range, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_corner_range, plane, 8);
CHECK_OFFSET(khaoz_tiles_corner_range, x0, 12);
CHECK_OFFSET(khaoz_tiles_corner_range, x1, 16);
CHECK_OFFSET(khaoz_tiles_corner_range, z0, 20);
CHECK_OFFSET(khaoz_tiles_corner_range, z1, 24);
CHECK_LAYOUT(khaoz_tiles_yaw_desc, 16, 4);
CHECK_OFFSET(khaoz_tiles_yaw_desc, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_yaw_desc, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_yaw_desc, rotation, 8);
CHECK_OFFSET(khaoz_tiles_yaw_desc, yaw_offset_degrees, 12);
CHECK_LAYOUT(khaoz_tiles_placement_desc, 60, 4);
CHECK_OFFSET(khaoz_tiles_placement_desc, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_placement_desc, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_placement_desc, region, 8);
CHECK_OFFSET(khaoz_tiles_placement_desc, object_slot, 16);
CHECK_OFFSET(khaoz_tiles_placement_desc, anchor_tile, 20);
CHECK_OFFSET(khaoz_tiles_placement_desc, size_x, 32);
CHECK_OFFSET(khaoz_tiles_placement_desc, size_z, 36);
CHECK_OFFSET(khaoz_tiles_placement_desc, rotation, 40);
CHECK_OFFSET(khaoz_tiles_placement_desc, yaw_offset_degrees, 44);
CHECK_OFFSET(khaoz_tiles_placement_desc, origin_x, 48);
CHECK_OFFSET(khaoz_tiles_placement_desc, origin_z, 52);
CHECK_OFFSET(khaoz_tiles_placement_desc, mode, 56);
CHECK_OFFSET(khaoz_tiles_placement_desc, reserved, 57);
CHECK_LAYOUT(khaoz_tiles_placement_row, 160, 8);
CHECK_OFFSET(khaoz_tiles_placement_row, object_id, 0);
CHECK_OFFSET(khaoz_tiles_placement_row, region, 8);
CHECK_OFFSET(khaoz_tiles_placement_row, object_slot, 16);
CHECK_OFFSET(khaoz_tiles_placement_row, anchor_tile, 20);
CHECK_OFFSET(khaoz_tiles_placement_row, rotation, 32);
CHECK_OFFSET(khaoz_tiles_placement_row, rotated_size_x, 36);
CHECK_OFFSET(khaoz_tiles_placement_row, rotated_size_z, 40);
CHECK_OFFSET(khaoz_tiles_placement_row, yaw_radians, 44);
CHECK_OFFSET(khaoz_tiles_placement_row, cos_yaw, 48);
CHECK_OFFSET(khaoz_tiles_placement_row, sin_yaw, 52);
CHECK_OFFSET(khaoz_tiles_placement_row, anchor, 56);
CHECK_OFFSET(khaoz_tiles_placement_row, anchor_local_x, 68);
CHECK_OFFSET(khaoz_tiles_placement_row, anchor_local_z, 72);
CHECK_OFFSET(khaoz_tiles_placement_row, local_to_world, 76);
CHECK_OFFSET(khaoz_tiles_placement_row, orientation, 140);
CHECK_OFFSET(khaoz_tiles_placement_row, has_object, 156);
CHECK_OFFSET(khaoz_tiles_placement_row, resolved, 157);
CHECK_OFFSET(khaoz_tiles_placement_row, roof, 158);
CHECK_OFFSET(khaoz_tiles_placement_row, reserved, 159);
_Static_assert(KHAOZ_TILES_PLACEMENT_SUPPLIED == 0 && KHAOZ_TILES_PLACEMENT_ATTACHED == 1, "placement modes");
CHECK_LAYOUT(khaoz_tiles_text_range, 12, 4);
CHECK_OFFSET(khaoz_tiles_text_range, offset_bytes, 0);
CHECK_OFFSET(khaoz_tiles_text_range, length_bytes, 4);
CHECK_OFFSET(khaoz_tiles_text_range, present, 8);
CHECK_OFFSET(khaoz_tiles_text_range, reserved, 9);
CHECK_LAYOUT(khaoz_tiles_walk_row, 120, 8);
CHECK_OFFSET(khaoz_tiles_walk_row, object_id, 0);
CHECK_OFFSET(khaoz_tiles_walk_row, region, 8);
CHECK_OFFSET(khaoz_tiles_walk_row, plane, 16);
CHECK_OFFSET(khaoz_tiles_walk_row, object_slot, 20);
CHECK_OFFSET(khaoz_tiles_walk_row, surface_slot, 24);
CHECK_OFFSET(khaoz_tiles_walk_row, archetype_key, 28);
CHECK_OFFSET(khaoz_tiles_walk_row, anchor_tile, 40);
CHECK_OFFSET(khaoz_tiles_walk_row, rotated_size_x, 52);
CHECK_OFFSET(khaoz_tiles_walk_row, rotated_size_z, 56);
CHECK_OFFSET(khaoz_tiles_walk_row, mesh_min_x, 60);
CHECK_OFFSET(khaoz_tiles_walk_row, mesh_max_x, 64);
CHECK_OFFSET(khaoz_tiles_walk_row, mesh_min_z, 68);
CHECK_OFFSET(khaoz_tiles_walk_row, mesh_max_z, 72);
CHECK_OFFSET(khaoz_tiles_walk_row, anchor_local_x, 76);
CHECK_OFFSET(khaoz_tiles_walk_row, anchor_local_z, 80);
CHECK_OFFSET(khaoz_tiles_walk_row, legacy_world_x, 84);
CHECK_OFFSET(khaoz_tiles_walk_row, legacy_world_z, 88);
CHECK_OFFSET(khaoz_tiles_walk_row, anchor_y, 92);
CHECK_OFFSET(khaoz_tiles_walk_row, local_height, 96);
CHECK_OFFSET(khaoz_tiles_walk_row, top_y, 100);
CHECK_OFFSET(khaoz_tiles_walk_row, cos_yaw, 104);
CHECK_OFFSET(khaoz_tiles_walk_row, sin_yaw, 108);
CHECK_OFFSET(khaoz_tiles_walk_row, roof, 112);
CHECK_OFFSET(khaoz_tiles_walk_row, valid, 113);
CHECK_OFFSET(khaoz_tiles_walk_row, reserved, 114);
CHECK_LAYOUT(khaoz_tiles_walk_buffers, 24, 8);
CHECK_OFFSET(khaoz_tiles_walk_buffers, rows, 0);
CHECK_OFFSET(khaoz_tiles_walk_buffers, text, 8);
CHECK_OFFSET(khaoz_tiles_walk_buffers, row_capacity, 16);
CHECK_OFFSET(khaoz_tiles_walk_buffers, text_capacity, 20);
CHECK_LAYOUT(khaoz_tiles_walk_counts, 16, 4);
CHECK_OFFSET(khaoz_tiles_walk_counts, rows_written, 0);
CHECK_OFFSET(khaoz_tiles_walk_counts, rows_required, 4);
CHECK_OFFSET(khaoz_tiles_walk_counts, text_written, 8);
CHECK_OFFSET(khaoz_tiles_walk_counts, text_required, 12);
CHECK_LAYOUT(khaoz_tiles_box, 28, 4);
CHECK_OFFSET(khaoz_tiles_box, min_x, 0);
CHECK_OFFSET(khaoz_tiles_box, max_x, 4);
CHECK_OFFSET(khaoz_tiles_box, min_y, 8);
CHECK_OFFSET(khaoz_tiles_box, max_y, 12);
CHECK_OFFSET(khaoz_tiles_box, min_z, 16);
CHECK_OFFSET(khaoz_tiles_box, max_z, 20);
CHECK_OFFSET(khaoz_tiles_box, yaw_degrees, 24);
CHECK_LAYOUT(khaoz_tiles_box_request, 84, 4);
CHECK_OFFSET(khaoz_tiles_box_request, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_box_request, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_box_request, region, 8);
CHECK_OFFSET(khaoz_tiles_box_request, object_slot, 16);
CHECK_OFFSET(khaoz_tiles_box_request, box_slot, 20);
CHECK_OFFSET(khaoz_tiles_box_request, anchor_tile, 24);
CHECK_OFFSET(khaoz_tiles_box_request, size_x, 36);
CHECK_OFFSET(khaoz_tiles_box_request, size_z, 40);
CHECK_OFFSET(khaoz_tiles_box_request, rotation, 44);
CHECK_OFFSET(khaoz_tiles_box_request, yaw_offset_degrees, 48);
CHECK_OFFSET(khaoz_tiles_box_request, box, 52);
CHECK_OFFSET(khaoz_tiles_box_request, mode, 80);
CHECK_OFFSET(khaoz_tiles_box_request, reserved, 81);
CHECK_LAYOUT(khaoz_tiles_placed_box, 88, 8);
CHECK_OFFSET(khaoz_tiles_placed_box, object_id, 0);
CHECK_OFFSET(khaoz_tiles_placed_box, region, 8);
CHECK_OFFSET(khaoz_tiles_placed_box, plane, 16);
CHECK_OFFSET(khaoz_tiles_placed_box, object_slot, 20);
CHECK_OFFSET(khaoz_tiles_placed_box, box_slot, 24);
CHECK_OFFSET(khaoz_tiles_placed_box, centre, 28);
CHECK_OFFSET(khaoz_tiles_placed_box, half_extents, 40);
CHECK_OFFSET(khaoz_tiles_placed_box, bottom, 52);
CHECK_OFFSET(khaoz_tiles_placed_box, top, 56);
CHECK_OFFSET(khaoz_tiles_placed_box, yaw_degrees, 60);
CHECK_OFFSET(khaoz_tiles_placed_box, orientation, 64);
CHECK_OFFSET(khaoz_tiles_placed_box, found, 80);
CHECK_OFFSET(khaoz_tiles_placed_box, reserved, 81);
CHECK_LAYOUT(khaoz_tiles_box_buffers, 16, 8);
CHECK_OFFSET(khaoz_tiles_box_buffers, boxes, 0);
CHECK_OFFSET(khaoz_tiles_box_buffers, box_capacity, 8);
CHECK_OFFSET(khaoz_tiles_box_buffers, reserved, 12);
CHECK_LAYOUT(khaoz_tiles_box_counts, 8, 4);
CHECK_OFFSET(khaoz_tiles_box_counts, boxes_written, 0);
CHECK_OFFSET(khaoz_tiles_box_counts, boxes_required, 4);
CHECK_LAYOUT(khaoz_tiles_authored_row, 72, 8);
CHECK_OFFSET(khaoz_tiles_authored_row, object_id, 0);
CHECK_OFFSET(khaoz_tiles_authored_row, region, 8);
CHECK_OFFSET(khaoz_tiles_authored_row, plane, 16);
CHECK_OFFSET(khaoz_tiles_authored_row, object_slot, 20);
CHECK_OFFSET(khaoz_tiles_authored_row, part_slot, 24);
CHECK_OFFSET(khaoz_tiles_authored_row, centre, 28);
CHECK_OFFSET(khaoz_tiles_authored_row, half_extents, 40);
CHECK_OFFSET(khaoz_tiles_authored_row, orientation, 52);
CHECK_OFFSET(khaoz_tiles_authored_row, kind, 68);
CHECK_OFFSET(khaoz_tiles_authored_row, reserved, 69);
CHECK_LAYOUT(khaoz_tiles_authored_buffers, 24, 8);
CHECK_OFFSET(khaoz_tiles_authored_buffers, boxes, 0);
CHECK_OFFSET(khaoz_tiles_authored_buffers, decks, 8);
CHECK_OFFSET(khaoz_tiles_authored_buffers, box_capacity, 16);
CHECK_OFFSET(khaoz_tiles_authored_buffers, deck_capacity, 20);
CHECK_LAYOUT(khaoz_tiles_authored_counts, 16, 4);
CHECK_OFFSET(khaoz_tiles_authored_counts, boxes_written, 0);
CHECK_OFFSET(khaoz_tiles_authored_counts, boxes_required, 4);
CHECK_OFFSET(khaoz_tiles_authored_counts, decks_written, 8);
CHECK_OFFSET(khaoz_tiles_authored_counts, decks_required, 12);
_Static_assert(KHAOZ_TILES_MASK_RECTANGLES == 0 && KHAOZ_TILES_MASK_COMPONENTS == 1, "mask modes");
CHECK_LAYOUT(khaoz_tiles_mask_desc, 32, 8);
CHECK_OFFSET(khaoz_tiles_mask_desc, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_mask_desc, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_mask_desc, cells, 8);
CHECK_OFFSET(khaoz_tiles_mask_desc, cell_count, 16);
CHECK_OFFSET(khaoz_tiles_mask_desc, width, 20);
CHECK_OFFSET(khaoz_tiles_mask_desc, height, 24);
CHECK_OFFSET(khaoz_tiles_mask_desc, reserved, 28);
CHECK_LAYOUT(khaoz_tiles_water_rectangle, 16, 4);
CHECK_OFFSET(khaoz_tiles_water_rectangle, x, 0);
CHECK_OFFSET(khaoz_tiles_water_rectangle, z, 4);
CHECK_OFFSET(khaoz_tiles_water_rectangle, width, 8);
CHECK_OFFSET(khaoz_tiles_water_rectangle, height, 12);
CHECK_LAYOUT(khaoz_tiles_water_body, 16, 4);
CHECK_OFFSET(khaoz_tiles_water_body, surface_y_metres, 0);
CHECK_OFFSET(khaoz_tiles_water_body, rectangle_offset, 4);
CHECK_OFFSET(khaoz_tiles_water_body, rectangle_count, 8);
CHECK_OFFSET(khaoz_tiles_water_body, has_surface, 12);
CHECK_OFFSET(khaoz_tiles_water_body, reserved, 13);
CHECK_LAYOUT(khaoz_tiles_water_buffers, 24, 8);
CHECK_OFFSET(khaoz_tiles_water_buffers, bodies, 0);
CHECK_OFFSET(khaoz_tiles_water_buffers, rectangles, 8);
CHECK_OFFSET(khaoz_tiles_water_buffers, body_capacity, 16);
CHECK_OFFSET(khaoz_tiles_water_buffers, rectangle_capacity, 20);
CHECK_LAYOUT(khaoz_tiles_water_counts, 16, 4);
CHECK_OFFSET(khaoz_tiles_water_counts, bodies_written, 0);
CHECK_OFFSET(khaoz_tiles_water_counts, bodies_required, 4);
CHECK_OFFSET(khaoz_tiles_water_counts, rectangles_written, 8);
CHECK_OFFSET(khaoz_tiles_water_counts, rectangles_required, 12);
_Static_assert(KHAOZ_TILES_CLEARANCE_SAMPLES == 1 && KHAOZ_TILES_CLEARANCE_SOLID == 2, "clearance demands");
CHECK_LAYOUT(khaoz_tiles_clearance_input, 20, 4);
CHECK_OFFSET(khaoz_tiles_clearance_input, ordinal, 0);
CHECK_OFFSET(khaoz_tiles_clearance_input, demand, 4);
CHECK_OFFSET(khaoz_tiles_clearance_input, reserved, 5);
CHECK_OFFSET(khaoz_tiles_clearance_input, mesh_ref, 8);
CHECK_LAYOUT(khaoz_tiles_clearance_input_buffers, 24, 8);
CHECK_OFFSET(khaoz_tiles_clearance_input_buffers, rows, 0);
CHECK_OFFSET(khaoz_tiles_clearance_input_buffers, text, 8);
CHECK_OFFSET(khaoz_tiles_clearance_input_buffers, row_capacity, 16);
CHECK_OFFSET(khaoz_tiles_clearance_input_buffers, text_capacity, 20);
CHECK_LAYOUT(khaoz_tiles_clearance_input_counts, 16, 4);
CHECK_OFFSET(khaoz_tiles_clearance_input_counts, rows_written, 0);
CHECK_OFFSET(khaoz_tiles_clearance_input_counts, rows_required, 4);
CHECK_OFFSET(khaoz_tiles_clearance_input_counts, text_written, 8);
CHECK_OFFSET(khaoz_tiles_clearance_input_counts, text_required, 12);
_Static_assert(KHAOZ_TILES_ACQUISITION_LOADED == 0 && KHAOZ_TILES_ACQUISITION_MISSING == 1 &&
                   KHAOZ_TILES_ACQUISITION_NULL_SUCCESS == 2 && KHAOZ_TILES_ACQUISITION_ARGUMENT_FAILURE == 3,
               "acquisition");
_Static_assert(KHAOZ_TILES_CLEARANCE_RULE_ISSUE == 1 && KHAOZ_TILES_CLEARANCE_MESH_ISSUE == 2 &&
                   KHAOZ_TILES_CLEARANCE_OVERLAP_ISSUE == 3,
               "clearance issue code");
_Static_assert(KHAOZ_TILES_CLEARANCE_SUBJECT == 0 && KHAOZ_TILES_CLEARANCE_OBSTACLE == 1, "clearance side");
_Static_assert(KHAOZ_TILES_CLEARANCE_MESH_NONE == 0 && KHAOZ_TILES_CLEARANCE_MESH_BLANK_REFERENCE == 1 &&
                   KHAOZ_TILES_CLEARANCE_MESH_MISSING == 2 && KHAOZ_TILES_CLEARANCE_MESH_NULL_SUCCESS == 3 &&
                   KHAOZ_TILES_CLEARANCE_MESH_ARGUMENT_FAILURE == 4 &&
                   KHAOZ_TILES_CLEARANCE_MESH_PARTIAL_TRIANGLE == 5 && KHAOZ_TILES_CLEARANCE_MESH_NO_TRIANGLES == 6 &&
                   KHAOZ_TILES_CLEARANCE_MESH_POSITION_NOT_FINITE == 7 &&
                   KHAOZ_TILES_CLEARANCE_MESH_INDEX_OUT_OF_RANGE == 8 && KHAOZ_TILES_CLEARANCE_MESH_TOO_MANY_CELLS == 9,
               "clearance mesh failure");
_Static_assert(KHAOZ_TILES_CLEARANCE_HAS_PLACE == 1 && KHAOZ_TILES_CLEARANCE_HAS_RESOURCE == 2 &&
                   KHAOZ_TILES_CLEARANCE_HAS_ELEMENT == 4 && KHAOZ_TILES_CLEARANCE_HAS_CELLS == 8,
               "clearance issue presence");
_Static_assert(KHAOZ_TILES_CLEARANCE_FATAL_NONE == 0 && KHAOZ_TILES_CLEARANCE_FATAL_PLACEMENT == 1 &&
                   KHAOZ_TILES_CLEARANCE_FATAL_SINGULAR_OBSTACLE == 2 &&
                   KHAOZ_TILES_CLEARANCE_FATAL_TOO_MANY_SAMPLES == 3,
               "clearance fatal");
CHECK_LAYOUT(khaoz_tiles_clearance_mesh_desc, 40, 8);
CHECK_OFFSET(khaoz_tiles_clearance_mesh_desc, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_clearance_mesh_desc, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_clearance_mesh_desc, positions, 8);
CHECK_OFFSET(khaoz_tiles_clearance_mesh_desc, indices, 16);
CHECK_OFFSET(khaoz_tiles_clearance_mesh_desc, position_count, 24);
CHECK_OFFSET(khaoz_tiles_clearance_mesh_desc, index_count, 28);
CHECK_OFFSET(khaoz_tiles_clearance_mesh_desc, ordinal, 32);
CHECK_OFFSET(khaoz_tiles_clearance_mesh_desc, outcome, 36);
CHECK_OFFSET(khaoz_tiles_clearance_mesh_desc, reserved, 37);
CHECK_LAYOUT(khaoz_tiles_clearance_math, 12, 4);
CHECK_OFFSET(khaoz_tiles_clearance_math, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_clearance_math, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_clearance_math, fused_steps, 8);
CHECK_OFFSET(khaoz_tiles_clearance_math, sse_inverse, 9);
CHECK_OFFSET(khaoz_tiles_clearance_math, reserved, 10);
CHECK_LAYOUT(khaoz_tiles_clearance_object, 32, 8);
CHECK_OFFSET(khaoz_tiles_clearance_object, id, 0);
CHECK_OFFSET(khaoz_tiles_clearance_object, tile, 8);
CHECK_OFFSET(khaoz_tiles_clearance_object, archetype, 20);
CHECK_LAYOUT(khaoz_tiles_clearance_issue, 144, 8);
CHECK_OFFSET(khaoz_tiles_clearance_issue, code, 0);
CHECK_OFFSET(khaoz_tiles_clearance_issue, side, 1);
CHECK_OFFSET(khaoz_tiles_clearance_issue, mesh_failure, 2);
CHECK_OFFSET(khaoz_tiles_clearance_issue, presence, 3);
CHECK_OFFSET(khaoz_tiles_clearance_issue, tag_offset, 4);
CHECK_OFFSET(khaoz_tiles_clearance_issue, tag_count, 8);
CHECK_OFFSET(khaoz_tiles_clearance_issue, resource, 12);
CHECK_OFFSET(khaoz_tiles_clearance_issue, element, 16);
CHECK_OFFSET(khaoz_tiles_clearance_issue, depth, 20);
CHECK_OFFSET(khaoz_tiles_clearance_issue, requested_cells, 24);
CHECK_OFFSET(khaoz_tiles_clearance_issue, rule, 32);
CHECK_OFFSET(khaoz_tiles_clearance_issue, piece, 44);
CHECK_OFFSET(khaoz_tiles_clearance_issue, mesh_ref, 56);
CHECK_OFFSET(khaoz_tiles_clearance_issue, region, 68);
CHECK_OFFSET(khaoz_tiles_clearance_issue, reserved, 76);
CHECK_OFFSET(khaoz_tiles_clearance_issue, subject, 80);
CHECK_OFFSET(khaoz_tiles_clearance_issue, obstacle, 112);
CHECK_LAYOUT(khaoz_tiles_clearance_failure, 56, 8);
CHECK_OFFSET(khaoz_tiles_clearance_failure, object_id, 0);
CHECK_OFFSET(khaoz_tiles_clearance_failure, region, 8);
CHECK_OFFSET(khaoz_tiles_clearance_failure, slot, 16);
CHECK_OFFSET(khaoz_tiles_clearance_failure, plane, 20);
CHECK_OFFSET(khaoz_tiles_clearance_failure, resource, 24);
CHECK_OFFSET(khaoz_tiles_clearance_failure, kind, 28);
CHECK_OFFSET(khaoz_tiles_clearance_failure, reserved, 29);
CHECK_OFFSET(khaoz_tiles_clearance_failure, outcome, 32);
CHECK_LAYOUT(khaoz_tiles_clearance_issue_buffers, 40, 8);
CHECK_OFFSET(khaoz_tiles_clearance_issue_buffers, rows, 0);
CHECK_OFFSET(khaoz_tiles_clearance_issue_buffers, tags, 8);
CHECK_OFFSET(khaoz_tiles_clearance_issue_buffers, text, 16);
CHECK_OFFSET(khaoz_tiles_clearance_issue_buffers, row_capacity, 24);
CHECK_OFFSET(khaoz_tiles_clearance_issue_buffers, tag_capacity, 28);
CHECK_OFFSET(khaoz_tiles_clearance_issue_buffers, text_capacity, 32);
CHECK_OFFSET(khaoz_tiles_clearance_issue_buffers, reserved, 36);
CHECK_LAYOUT(khaoz_tiles_clearance_issue_counts, 80, 8);
CHECK_OFFSET(khaoz_tiles_clearance_issue_counts, rows_written, 0);
CHECK_OFFSET(khaoz_tiles_clearance_issue_counts, rows_required, 4);
CHECK_OFFSET(khaoz_tiles_clearance_issue_counts, tags_written, 8);
CHECK_OFFSET(khaoz_tiles_clearance_issue_counts, tags_required, 12);
CHECK_OFFSET(khaoz_tiles_clearance_issue_counts, text_written, 16);
CHECK_OFFSET(khaoz_tiles_clearance_issue_counts, text_required, 20);
CHECK_OFFSET(khaoz_tiles_clearance_issue_counts, failure, 24);
CHECK_LAYOUT(khaoz_tiles_cell_request, 24, 4);
CHECK_OFFSET(khaoz_tiles_cell_request, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_cell_request, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_cell_request, tile, 8);
CHECK_OFFSET(khaoz_tiles_cell_request, include_no_draw, 20);
CHECK_OFFSET(khaoz_tiles_cell_request, reserved, 21);
CHECK_LAYOUT(khaoz_tiles_cell_desc, 16, 4);
CHECK_OFFSET(khaoz_tiles_cell_desc, underlay, 0);
CHECK_OFFSET(khaoz_tiles_cell_desc, overlay, 2);
CHECK_OFFSET(khaoz_tiles_cell_desc, settings, 4);
CHECK_OFFSET(khaoz_tiles_cell_desc, authored_shape, 5);
CHECK_OFFSET(khaoz_tiles_cell_desc, raw_rotation, 6);
CHECK_OFFSET(khaoz_tiles_cell_desc, effective_cut, 7);
CHECK_OFFSET(khaoz_tiles_cell_desc, split_sw_ne, 8);
CHECK_OFFSET(khaoz_tiles_cell_desc, drawable, 9);
CHECK_OFFSET(khaoz_tiles_cell_desc, reserved, 10);
CHECK_OFFSET(khaoz_tiles_cell_desc, triangle_count, 12);
CHECK_LAYOUT(khaoz_tiles_lattice_triangle, 4, 1);
CHECK_OFFSET(khaoz_tiles_lattice_triangle, a, 0);
CHECK_OFFSET(khaoz_tiles_lattice_triangle, b, 1);
CHECK_OFFSET(khaoz_tiles_lattice_triangle, c, 2);
CHECK_OFFSET(khaoz_tiles_lattice_triangle, overlay, 3);
CHECK_LAYOUT(khaoz_tiles_triangle_buffers, 16, 8);
CHECK_OFFSET(khaoz_tiles_triangle_buffers, triangles, 0);
CHECK_OFFSET(khaoz_tiles_triangle_buffers, triangle_capacity, 8);
CHECK_OFFSET(khaoz_tiles_triangle_buffers, reserved, 12);
CHECK_LAYOUT(khaoz_tiles_triangle_counts, 8, 4);
CHECK_OFFSET(khaoz_tiles_triangle_counts, triangles_written, 0);
CHECK_OFFSET(khaoz_tiles_triangle_counts, triangles_required, 4);
CHECK_LAYOUT(khaoz_tiles_mesh_buffers, 24, 8);
CHECK_OFFSET(khaoz_tiles_mesh_buffers, positions, 0);
CHECK_OFFSET(khaoz_tiles_mesh_buffers, indices, 8);
CHECK_OFFSET(khaoz_tiles_mesh_buffers, position_capacity, 16);
CHECK_OFFSET(khaoz_tiles_mesh_buffers, index_capacity, 20);
CHECK_LAYOUT(khaoz_tiles_mesh_counts, 16, 4);
CHECK_OFFSET(khaoz_tiles_mesh_counts, positions_written, 0);
CHECK_OFFSET(khaoz_tiles_mesh_counts, positions_required, 4);
CHECK_OFFSET(khaoz_tiles_mesh_counts, indices_written, 8);
CHECK_OFFSET(khaoz_tiles_mesh_counts, indices_required, 12);
CHECK_LAYOUT(khaoz_tiles_lattice_request, 32, 4);
CHECK_OFFSET(khaoz_tiles_lattice_request, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_lattice_request, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_lattice_request, tile, 8);
CHECK_OFFSET(khaoz_tiles_lattice_request, origin_x, 20);
CHECK_OFFSET(khaoz_tiles_lattice_request, origin_z, 24);
CHECK_OFFSET(khaoz_tiles_lattice_request, point, 28);
CHECK_OFFSET(khaoz_tiles_lattice_request, reserved, 29);
_Static_assert(KHAOZ_TILES_LATTICE_SW == 0 && KHAOZ_TILES_LATTICE_SE == 1 && KHAOZ_TILES_LATTICE_NW == 2 &&
                   KHAOZ_TILES_LATTICE_NE == 3 && KHAOZ_TILES_LATTICE_MID_S == 4 && KHAOZ_TILES_LATTICE_MID_E == 5 &&
                   KHAOZ_TILES_LATTICE_MID_N == 6 && KHAOZ_TILES_LATTICE_MID_W == 7,
               "lattice points");
CHECK_LAYOUT(khaoz_tiles_map_region, 24, 8);
CHECK_OFFSET(khaoz_tiles_map_region, key, 0);
CHECK_OFFSET(khaoz_tiles_map_region, flags, 8);
CHECK_OFFSET(khaoz_tiles_map_region, flag_count, 16);
CHECK_OFFSET(khaoz_tiles_map_region, action, 20);
CHECK_OFFSET(khaoz_tiles_map_region, reserved, 21);
CHECK_LAYOUT(khaoz_tiles_map_patch, 56, 8);
CHECK_OFFSET(khaoz_tiles_map_patch, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_map_patch, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_map_patch, lineage, 8);
CHECK_OFFSET(khaoz_tiles_map_patch, expected_base, 16);
CHECK_OFFSET(khaoz_tiles_map_patch, regions, 24);
CHECK_OFFSET(khaoz_tiles_map_patch, order, 32);
CHECK_OFFSET(khaoz_tiles_map_patch, region_count, 40);
CHECK_OFFSET(khaoz_tiles_map_patch, order_count, 44);
CHECK_OFFSET(khaoz_tiles_map_patch, plane_count, 48);
CHECK_OFFSET(khaoz_tiles_map_patch, reserved, 52);
CHECK_LAYOUT(khaoz_tiles_map_buffers, 24, 8);
CHECK_OFFSET(khaoz_tiles_map_buffers, keys, 0);
CHECK_OFFSET(khaoz_tiles_map_buffers, flags, 8);
CHECK_OFFSET(khaoz_tiles_map_buffers, key_capacity, 16);
CHECK_OFFSET(khaoz_tiles_map_buffers, flag_capacity, 20);
CHECK_LAYOUT(khaoz_tiles_map_counts, 20, 4);
CHECK_OFFSET(khaoz_tiles_map_counts, plane_count, 0);
CHECK_OFFSET(khaoz_tiles_map_counts, keys_written, 4);
CHECK_OFFSET(khaoz_tiles_map_counts, keys_required, 8);
CHECK_OFFSET(khaoz_tiles_map_counts, flags_written, 12);
CHECK_OFFSET(khaoz_tiles_map_counts, flags_required, 16);
CHECK_LAYOUT(khaoz_tiles_tile_rect, 16, 4);
CHECK_OFFSET(khaoz_tiles_tile_rect, x, 0);
CHECK_OFFSET(khaoz_tiles_tile_rect, z, 4);
CHECK_OFFSET(khaoz_tiles_tile_rect, width, 8);
CHECK_OFFSET(khaoz_tiles_tile_rect, height, 12);
CHECK_LAYOUT(khaoz_tiles_collision_request, 64, 8);
CHECK_OFFSET(khaoz_tiles_collision_request, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_collision_request, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_collision_request, prior_map, 8);
CHECK_OFFSET(khaoz_tiles_collision_request, prior_context, 16);
CHECK_OFFSET(khaoz_tiles_collision_request, dirty, 40);
CHECK_OFFSET(khaoz_tiles_collision_request, plane, 56);
CHECK_OFFSET(khaoz_tiles_collision_request, mode, 60);
CHECK_OFFSET(khaoz_tiles_collision_request, reserved, 61);
CHECK_LAYOUT(khaoz_tiles_collision_region, 16, 4);
CHECK_OFFSET(khaoz_tiles_collision_region, key, 0);
CHECK_OFFSET(khaoz_tiles_collision_region, flag_offset, 8);
CHECK_OFFSET(khaoz_tiles_collision_region, flag_count, 12);
CHECK_LAYOUT(khaoz_tiles_collision_operation, 12, 4);
CHECK_OFFSET(khaoz_tiles_collision_operation, key, 0);
CHECK_OFFSET(khaoz_tiles_collision_operation, action, 8);
CHECK_OFFSET(khaoz_tiles_collision_operation, reserved, 9);
CHECK_LAYOUT(khaoz_tiles_collision_buffers, 40, 8);
CHECK_OFFSET(khaoz_tiles_collision_buffers, regions, 0);
CHECK_OFFSET(khaoz_tiles_collision_buffers, flags, 8);
CHECK_OFFSET(khaoz_tiles_collision_buffers, operations, 16);
CHECK_OFFSET(khaoz_tiles_collision_buffers, region_capacity, 24);
CHECK_OFFSET(khaoz_tiles_collision_buffers, flag_capacity, 28);
CHECK_OFFSET(khaoz_tiles_collision_buffers, operation_capacity, 32);
CHECK_OFFSET(khaoz_tiles_collision_buffers, reserved, 36);
CHECK_LAYOUT(khaoz_tiles_collision_counts, 28, 4);
CHECK_OFFSET(khaoz_tiles_collision_counts, plane_count, 0);
CHECK_OFFSET(khaoz_tiles_collision_counts, regions_written, 4);
CHECK_OFFSET(khaoz_tiles_collision_counts, regions_required, 8);
CHECK_OFFSET(khaoz_tiles_collision_counts, flags_written, 12);
CHECK_OFFSET(khaoz_tiles_collision_counts, flags_required, 16);
CHECK_OFFSET(khaoz_tiles_collision_counts, operations_written, 20);
CHECK_OFFSET(khaoz_tiles_collision_counts, operations_required, 24);
_Static_assert(KHAOZ_TILES_COLLISION_FULL == 0 && KHAOZ_TILES_COLLISION_INCREMENTAL == 1, "collision modes");
CHECK_LAYOUT(khaoz_tiles_path_request, 64, 8);
CHECK_OFFSET(khaoz_tiles_path_request, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_path_request, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_path_request, goals, 8);
CHECK_OFFSET(khaoz_tiles_path_request, goal_count, 16);
CHECK_OFFSET(khaoz_tiles_path_request, plane, 20);
CHECK_OFFSET(khaoz_tiles_path_request, start, 24);
CHECK_OFFSET(khaoz_tiles_path_request, goal, 36);
CHECK_OFFSET(khaoz_tiles_path_request, agent_size, 48);
CHECK_OFFSET(khaoz_tiles_path_request, radius, 52);
CHECK_OFFSET(khaoz_tiles_path_request, mode, 56);
CHECK_OFFSET(khaoz_tiles_path_request, reserved, 57);
CHECK_LAYOUT(khaoz_tiles_plane_tile, 8, 4);
CHECK_OFFSET(khaoz_tiles_plane_tile, x, 0);
CHECK_OFFSET(khaoz_tiles_plane_tile, z, 4);
CHECK_LAYOUT(khaoz_tiles_path_record, 48, 8);
CHECK_OFFSET(khaoz_tiles_path_record, search, 0);
CHECK_OFFSET(khaoz_tiles_path_record, plane, 8);
CHECK_OFFSET(khaoz_tiles_path_record, start, 12);
CHECK_OFFSET(khaoz_tiles_path_record, origin, 20);
CHECK_OFFSET(khaoz_tiles_path_record, endpoint, 28);
CHECK_OFFSET(khaoz_tiles_path_record, side, 36);
CHECK_OFFSET(khaoz_tiles_path_record, length, 40);
CHECK_OFFSET(khaoz_tiles_path_record, reserved, 44);
CHECK_LAYOUT(khaoz_tiles_path_requirements, 16, 4);
CHECK_OFFSET(khaoz_tiles_path_requirements, distances, 0);
CHECK_OFFSET(khaoz_tiles_path_requirements, parents, 4);
CHECK_OFFSET(khaoz_tiles_path_requirements, queue, 8);
CHECK_OFFSET(khaoz_tiles_path_requirements, goal_cells, 12);
CHECK_LAYOUT(khaoz_tiles_path_workspace, 120, 8);
CHECK_OFFSET(khaoz_tiles_path_workspace, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_path_workspace, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_path_workspace, distances, 8);
CHECK_OFFSET(khaoz_tiles_path_workspace, parents, 16);
CHECK_OFFSET(khaoz_tiles_path_workspace, queue, 24);
CHECK_OFFSET(khaoz_tiles_path_workspace, goal_cells, 32);
CHECK_OFFSET(khaoz_tiles_path_workspace, distance_capacity, 40);
CHECK_OFFSET(khaoz_tiles_path_workspace, parent_capacity, 44);
CHECK_OFFSET(khaoz_tiles_path_workspace, queue_capacity, 48);
CHECK_OFFSET(khaoz_tiles_path_workspace, goal_cell_capacity, 52);
CHECK_OFFSET(khaoz_tiles_path_workspace, active, 56);
CHECK_OFFSET(khaoz_tiles_path_workspace, used, 104);
CHECK_LAYOUT(khaoz_tiles_path_result, 72, 8);
CHECK_OFFSET(khaoz_tiles_path_result, path, 0);
CHECK_OFFSET(khaoz_tiles_path_result, expanded_cells, 48);
CHECK_OFFSET(khaoz_tiles_path_result, goal_index, 56);
CHECK_OFFSET(khaoz_tiles_path_result, searches, 60);
CHECK_OFFSET(khaoz_tiles_path_result, reached, 64);
CHECK_OFFSET(khaoz_tiles_path_result, reserved, 65);
CHECK_LAYOUT(khaoz_tiles_path_buffers, 16, 8);
CHECK_OFFSET(khaoz_tiles_path_buffers, steps, 0);
CHECK_OFFSET(khaoz_tiles_path_buffers, step_capacity, 8);
CHECK_OFFSET(khaoz_tiles_path_buffers, reserved, 12);
CHECK_LAYOUT(khaoz_tiles_path_counts, 8, 4);
CHECK_OFFSET(khaoz_tiles_path_counts, steps_written, 0);
CHECK_OFFSET(khaoz_tiles_path_counts, steps_required, 4);
_Static_assert(KHAOZ_TILES_PATH_SINGLE == 0 && KHAOZ_TILES_PATH_ORDERED == 1, "path modes");

_Static_assert(KHAOZ_TILES_DIRECTION_WEST == 0 && KHAOZ_TILES_DIRECTION_EAST == 1 && KHAOZ_TILES_DIRECTION_SOUTH == 2 &&
                   KHAOZ_TILES_DIRECTION_NORTH == 3 && KHAOZ_TILES_DIRECTION_SOUTHWEST == 4 &&
                   KHAOZ_TILES_DIRECTION_SOUTHEAST == 5 && KHAOZ_TILES_DIRECTION_NORTHWEST == 6 &&
                   KHAOZ_TILES_DIRECTION_NORTHEAST == 7,
               "direction tags");
_Static_assert(KHAOZ_TILES_CORNER_LEGACY == 0 && KHAOZ_TILES_CORNER_STRICT == 1, "corner modes");
_Static_assert(KHAOZ_TILES_CORNER_MISSING == 0 && KHAOZ_TILES_CORNER_KNOWN_UNLOADED == 1 &&
                   KHAOZ_TILES_CORNER_AVAILABLE == 2,
               "corner availability");
_Static_assert(KHAOZ_TILES_RESIDENT == 1 && KHAOZ_TILES_UNLOADED == 2 && KHAOZ_TILES_ABSENT == 3, "membership tags");
_Static_assert(KHAOZ_TILES_FIELDS == 1 && KHAOZ_TILES_REGION == 2 && KHAOZ_TILES_WORLD_IDENTITY == 3 &&
                   KHAOZ_TILES_CATALOG == 4 && KHAOZ_TILES_RESIDENTS == 5 && KHAOZ_TILES_MANIFEST == 6 &&
                   KHAOZ_TILES_MEMBERSHIP == 7 && KHAOZ_TILES_CATALOG_IDENTITY == 8,
               "operation tags");
_Static_assert(KHAOZ_TILES_WRONG_FAMILY == 1 && KHAOZ_TILES_WRONG_LINEAGE == 2 && KHAOZ_TILES_WRONG_BINDING == 3 &&
                   KHAOZ_TILES_INCOMPLETE_SCOPE == 4 && KHAOZ_TILES_UNCOVERED_FIELD == 5 &&
                   KHAOZ_TILES_STALE_BASE == 6 && KHAOZ_TILES_CATALOG_UNAVAILABLE == 8 &&
                   KHAOZ_TILES_CATALOG_NOT_BUILDING == 9 && KHAOZ_TILES_CATALOG_ORDINAL == 10 &&
                   KHAOZ_TILES_CATALOG_INCOMPLETE == 11 && KHAOZ_TILES_HASH_CASE_MISMATCH == 13,
               "admission reason tags");
_Static_assert(KHAOZ_TILES_REMOVE == 1 && KHAOZ_TILES_UPSERT == 2 && KHAOZ_TILES_NONE == 0 &&
                   KHAOZ_TILES_BUILDING == 1 && KHAOZ_TILES_COMPLETE == 2,
               "publication tags");
_Static_assert(KHAOZ_TILES_OUTCOME_NONE == 0 && KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE == 1 &&
                   KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE == 2 && KHAOZ_TILES_OUTCOME_NULL_REFERENCE == 3 &&
                   KHAOZ_TILES_OUTCOME_INVALID_OPERATION == 4,
               "outcome kinds");
_Static_assert(KHAOZ_TILES_PARAMETER_NONE == 0 && KHAOZ_TILES_PARAMETER_PLANE == 1 && KHAOZ_TILES_PARAMETER_P == 2 &&
                   KHAOZ_TILES_PARAMETER_AGENT_SIZE == 3 && KHAOZ_TILES_PARAMETER_D == 4 &&
                   KHAOZ_TILES_PARAMETER_N == 5 && KHAOZ_TILES_PARAMETER_MAX_RADIUS == 6 &&
                   KHAOZ_TILES_PARAMETER_START == 7 && KHAOZ_TILES_PARAMETER_PLANE_COUNT == 8,
               "outcome parameters");
_Static_assert(KHAOZ_TILES_OUTCOME_FIELD_NONE == 0 && KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS == 1 &&
                   KHAOZ_TILES_OUTCOME_FIELD_UNDERLAY == 2 && KHAOZ_TILES_OUTCOME_FIELD_OVERLAY == 3 &&
                   KHAOZ_TILES_OUTCOME_FIELD_OVERLAY_SHAPE == 4 && KHAOZ_TILES_OUTCOME_FIELD_OVERLAY_ROTATION == 5 &&
                   KHAOZ_TILES_OUTCOME_FIELD_SETTINGS == 6 && KHAOZ_TILES_OUTCOME_FIELD_OBJECTS == 7 &&
                   KHAOZ_TILES_OUTCOME_FIELD_X_FAR_EDGE == 8 && KHAOZ_TILES_OUTCOME_FIELD_Z_FAR_EDGE == 9 &&
                   KHAOZ_TILES_OUTCOME_FIELD_COLLISION_BOXES == 10,
               "outcome fields");
_Static_assert(KHAOZ_TILES_OUTCOME_HAS_KEY == 1 && KHAOZ_TILES_OUTCOME_HAS_PLANE == 2 &&
                   KHAOZ_TILES_OUTCOME_HAS_INDEX == 4,
               "outcome presence bits");
_Static_assert(KHAOZ_TILES_COLLIDER_OBJECT == 3 && KHAOZ_TILES_COLLIDER_WALK_SURFACE == 4, "collider kinds");
_Static_assert(KHAOZ_TILES_FAMILY_WORLD == 1 && KHAOZ_TILES_FAMILY_FOLIAGE == 2 && KHAOZ_TILES_FAMILY_CLEARANCE == 3 &&
                   KHAOZ_TILES_FAMILY_ADMISSION == 4 && KHAOZ_TILES_FAMILY_INPUT_CONTRACT == 5 &&
                   KHAOZ_TILES_FAMILY_WRITE == 6,
               "refusal family tags");
_Static_assert(KHAOZ_TILES_WRITE_NUMBER_NOT_FINITE == 1 && KHAOZ_TILES_WRITE_MARKER_NAME_MISSING == 2 &&
                   KHAOZ_TILES_WRITE_REGION_HASH_MISSING == 3 && KHAOZ_TILES_WRITE_SLOT_EMPTY == 4 &&
                   KHAOZ_TILES_WRITE_REGION_PAST_LAST_TILE == 5 && KHAOZ_TILES_WRITE_PREFAB_PLANES_MISSING == 6,
               "write reason tags");
_Static_assert(KHAOZ_TILES_HAS_REGION == 1 && KHAOZ_TILES_HAS_PLANE == 2 && KHAOZ_TILES_HAS_OBJECT_ID == 4,
               "scalar presence bits");
_Static_assert(KHAOZ_TILES_REASON_REGION_MISSING == 0 && KHAOZ_TILES_REASON_LAYER_ALREADY_PLACED == 149,
               "reason range");
_Static_assert(KHAOZ_TILES_FIELD_SOURCE == 1 && KHAOZ_TILES_FIELD_FIELD == 2 && KHAOZ_TILES_FIELD_EXPECTED_HASH == 3 &&
                   KHAOZ_TILES_FIELD_ACTUAL_HASH == 4 && KHAOZ_TILES_FIELD_FIRST_SOURCE == 5 &&
                   KHAOZ_TILES_FIELD_SCHEMA_FIELDS == 6 && KHAOZ_TILES_FIELD_SCHEMA_FINDINGS == 7 &&
                   KHAOZ_TILES_FIELD_INNER_CAUSE == 8 && KHAOZ_TILES_FIELD_FOLIAGE_EXPECTED_COUNT == 101,
               "detail field tags");
_Static_assert(KHAOZ_TILES_WIRE_BOOL == 1 && KHAOZ_TILES_WIRE_U16 == 3 && KHAOZ_TILES_WIRE_I32 == 7 &&
                   KHAOZ_TILES_WIRE_I64 == 8 && KHAOZ_TILES_WIRE_F32 == 9 && KHAOZ_TILES_WIRE_UTF8 == 11 &&
                   KHAOZ_TILES_WIRE_BYTES == 12 && KHAOZ_TILES_WIRE_ROWS == 15 && KHAOZ_TILES_WIRE_RAW_UTF16_LE == 16 &&
                   KHAOZ_TILES_WIRE_REGION_COORD == 17 && KHAOZ_TILES_WIRE_TILE_COORD == 18,
               "detail wire types");

CHECK_LAYOUT(khaoz_tiles_collider_options, 12, 4);
CHECK_LAYOUT(khaoz_tiles_collider_row, 104, 8);
CHECK_OFFSET(khaoz_tiles_collider_row, position, 28);
CHECK_OFFSET(khaoz_tiles_collider_row, orientation, 52);
CHECK_OFFSET(khaoz_tiles_collider_row, minimum, 68);
CHECK_OFFSET(khaoz_tiles_collider_row, mesh_first, 92);
CHECK_OFFSET(khaoz_tiles_collider_row, kind, 100);
CHECK_LAYOUT(khaoz_tiles_collider_buffers, 32, 8);
CHECK_LAYOUT(khaoz_tiles_collider_counts, 48, 4);
CHECK_OFFSET(khaoz_tiles_collider_counts, hash, 16);
CHECK_LAYOUT(khaoz_tiles_ground_snapshot_cell, 16, 4);
CHECK_LAYOUT(khaoz_tiles_ground_snapshot_triangle, 40, 4);
CHECK_OFFSET(khaoz_tiles_ground_snapshot_triangle, first, 4);
CHECK_LAYOUT(khaoz_tiles_ground_snapshot_buffers, 24, 8);
CHECK_LAYOUT(khaoz_tiles_ground_snapshot_counts, 88, 4);
CHECK_OFFSET(khaoz_tiles_ground_snapshot_counts, fingerprint, 24);
CHECK_OFFSET(khaoz_tiles_ground_snapshot_counts, content_id, 56);

int main(void) {
    const khaoz_tiles_refusal refusal = {.present = 1, .family = KHAOZ_TILES_FAMILY_WORLD, .has_reason = 1};
    const khaoz_tiles_refusal absent = {0};
    return khaoz_native_abi_version() != KHAOZ_NATIVE_ABI_VERSION || refusal.present != 1 || refusal.has_reason != 1 ||
           refusal.reason != KHAOZ_TILES_REASON_REGION_MISSING || absent.present != 0 || absent.has_reason != 0;
}
