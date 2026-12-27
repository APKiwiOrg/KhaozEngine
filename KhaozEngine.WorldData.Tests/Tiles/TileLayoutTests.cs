using System;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_scalar_presence;

namespace KhaozEngine.Tests.WorldData;

public sealed unsafe class TileLayoutTests
{
    [NativeFact]
    public void RecordsMatchC11Layout()
    {
        Assert.Equal(KHAOZ_NATIVE_ABI_VERSION, khaoz_native_abi_version());
        CheckLayout<khaoz_tiles_byte_view>(24, 8,
            (nameof(khaoz_tiles_byte_view.byte_size), 0), (nameof(khaoz_tiles_byte_view.abi_version), 4),
            (nameof(khaoz_tiles_byte_view.bytes), 8), (nameof(khaoz_tiles_byte_view.count), 16),
            (nameof(khaoz_tiles_byte_view.reserved), 20));
        CheckLayout<khaoz_tiles_digest256>(32, 1, (nameof(khaoz_tiles_digest256.bytes), 0));
        CheckVocabulary<khaoz_tiles_action>(4, "a0cd649b962013ba8e2d77dbe70599ee8937dfbc8095086ab488859b1feb26b2");
        CheckVocabulary<khaoz_tiles_patch_tag>(2, "47764cb83cf8db0a511e303002936c66e88fac53aad44d010ad40cdfad048b0f");
        CheckVocabulary<khaoz_tiles_selection>(3, "78803fdd71d7a732c8f0418fc1094cd7506f8bfebaa5cd387845a760c70e424e");
        CheckVocabulary<khaoz_tiles_membership>(4, "93b59b4f2ddd4051ac791da1c1be0e3b9d20df710d7710ef7378a9d026788061");
        CheckVocabulary<khaoz_tiles_operation>(8, "e357b9b34042e658cf2b8ef8ae2e01c27d39b28f50abc1e735954f57af8e62cf");
        CheckLayout<khaoz_tiles_canonical_desc>(64, 8,
            (nameof(khaoz_tiles_canonical_desc.byte_size), 0),
            (nameof(khaoz_tiles_canonical_desc.abi_version), 4),
            (nameof(khaoz_tiles_canonical_desc.lease), 8),
            (nameof(khaoz_tiles_canonical_desc.expected_lineage), 16),
            (nameof(khaoz_tiles_canonical_desc.key), 24),
            (nameof(khaoz_tiles_canonical_desc.revision), 32),
            (nameof(khaoz_tiles_canonical_desc.canonical), 40));
        CheckLayout<khaoz_tiles_hash_case>(32, 8,
            (nameof(khaoz_tiles_hash_case.key), 0),
            (nameof(khaoz_tiles_hash_case.raw), 8),
            (nameof(khaoz_tiles_hash_case.lower), 16),
            (nameof(khaoz_tiles_hash_case.count), 24),
            (nameof(khaoz_tiles_hash_case.present), 28));
        CheckVocabulary<khaoz_tiles_admission_reason>(13, "437038ff87da4b2b3853ea252baf353a829f04cd3d67276ac403dabcca12e6cb");
        CheckVocabulary<khaoz_tiles_identity_kind>(3, "95bf4b1182fa8b77ea1894fe1a88fb646c56fa1e4d7bb6576f2e0c157b34dbfa");
        CheckVocabulary<khaoz_tiles_file_tag>(2, "b523260e8f99b8d80479707d61d7f06376d39fe7cee166b8aa00363d227ac992");
        CheckVocabulary<khaoz_tiles_input_failure>(5, "b9a4dd136fff59832d52e47fc0e00ac8ce7bc8379c019de9f3de07105e3f0ddc");
        CheckLayout<khaoz_tiles_catalog_source>(40, 8,
            (nameof(khaoz_tiles_catalog_source.byte_size), 0),
            (nameof(khaoz_tiles_catalog_source.abi_version), 4),
            (nameof(khaoz_tiles_catalog_source.name), 8),
            (nameof(khaoz_tiles_catalog_source.bytes), 16),
            (nameof(khaoz_tiles_catalog_source.name_bytes), 24),
            (nameof(khaoz_tiles_catalog_source.count), 28),
            (nameof(khaoz_tiles_catalog_source.is_file), 32),
            (nameof(khaoz_tiles_catalog_source.reserved), 36));
        CheckLayout<khaoz_tiles_catalog_buffers>(24, 8,
            (nameof(khaoz_tiles_catalog_buffers.materials), 0),
            (nameof(khaoz_tiles_catalog_buffers.archetypes), 8),
            (nameof(khaoz_tiles_catalog_buffers.material_capacity), 16),
            (nameof(khaoz_tiles_catalog_buffers.archetype_capacity), 20));
        CheckLayout<khaoz_tiles_catalog_counts>(32, 8,
            (nameof(khaoz_tiles_catalog_counts.lineage), 0),
            (nameof(khaoz_tiles_catalog_counts.binding), 8),
            (nameof(khaoz_tiles_catalog_counts.materials_written), 16),
            (nameof(khaoz_tiles_catalog_counts.materials_required), 20),
            (nameof(khaoz_tiles_catalog_counts.archetypes_written), 24),
            (nameof(khaoz_tiles_catalog_counts.archetypes_required), 28));
        CheckLayout<khaoz_tiles_region_coord>(8, 4,
            (nameof(khaoz_tiles_region_coord.rx), 0),
            (nameof(khaoz_tiles_region_coord.rz), 4));
        CheckLayout<khaoz_tiles_manifest_desc>(40, 8,
            (nameof(khaoz_tiles_manifest_desc.byte_size), 0),
            (nameof(khaoz_tiles_manifest_desc.abi_version), 4),
            (nameof(khaoz_tiles_manifest_desc.path), 8),
            (nameof(khaoz_tiles_manifest_desc.bytes), 16),
            (nameof(khaoz_tiles_manifest_desc.path_bytes), 24),
            (nameof(khaoz_tiles_manifest_desc.count), 28),
            (nameof(khaoz_tiles_manifest_desc.tag), 32),
            (nameof(khaoz_tiles_manifest_desc.reserved), 36));
        CheckLayout<khaoz_tiles_region_input>(40, 8,
            (nameof(khaoz_tiles_region_input.byte_size), 0),
            (nameof(khaoz_tiles_region_input.abi_version), 4),
            (nameof(khaoz_tiles_region_input.path), 8),
            (nameof(khaoz_tiles_region_input.bytes), 16),
            (nameof(khaoz_tiles_region_input.path_bytes), 24),
            (nameof(khaoz_tiles_region_input.count), 28),
            (nameof(khaoz_tiles_region_input.requested), 32));
        CheckLayout<khaoz_tiles_manifest_buffers>(24, 8,
            (nameof(khaoz_tiles_manifest_buffers.rows), 0),
            (nameof(khaoz_tiles_manifest_buffers.loaded), 8),
            (nameof(khaoz_tiles_manifest_buffers.row_capacity), 16),
            (nameof(khaoz_tiles_manifest_buffers.loaded_capacity), 20));
        CheckLayout<khaoz_tiles_manifest_counts>(24, 8,
            (nameof(khaoz_tiles_manifest_counts.lineage), 0),
            (nameof(khaoz_tiles_manifest_counts.rows_written), 8),
            (nameof(khaoz_tiles_manifest_counts.rows_required), 12),
            (nameof(khaoz_tiles_manifest_counts.loaded_written), 16),
            (nameof(khaoz_tiles_manifest_counts.loaded_required), 20));
        CheckLayout<khaoz_tiles_region_buffers>(24, 8,
            (nameof(khaoz_tiles_region_buffers.rows), 0),
            (nameof(khaoz_tiles_region_buffers.hash), 8),
            (nameof(khaoz_tiles_region_buffers.row_capacity), 16),
            (nameof(khaoz_tiles_region_buffers.hash_capacity), 20));
        CheckLayout<khaoz_tiles_region_counts>(48, 8,
            (nameof(khaoz_tiles_region_counts.lineage), 0),
            (nameof(khaoz_tiles_region_counts.revision), 8),
            (nameof(khaoz_tiles_region_counts.key), 16),
            (nameof(khaoz_tiles_region_counts.rows_written), 24),
            (nameof(khaoz_tiles_region_counts.rows_required), 28),
            (nameof(khaoz_tiles_region_counts.hash_written), 32),
            (nameof(khaoz_tiles_region_counts.hash_required), 36),
            (nameof(khaoz_tiles_region_counts.canonical_valid), 40),
            (nameof(khaoz_tiles_region_counts.verified_original), 44));
        CheckLayout<khaoz_tiles_file_info>(48, 8,
            (nameof(khaoz_tiles_file_info.lineage), 0),
            (nameof(khaoz_tiles_file_info.written), 8),
            (nameof(khaoz_tiles_file_info.required), 12),
            (nameof(khaoz_tiles_file_info.sha256), 16));
        CheckLayout<khaoz_tiles_read_context>(24, 8,
            (nameof(khaoz_tiles_read_context.byte_size), 0),
            (nameof(khaoz_tiles_read_context.abi_version), 4),
            (nameof(khaoz_tiles_read_context.expected_lineage), 8),
            (nameof(khaoz_tiles_read_context.expected_binding), 16));
        CheckLayout<khaoz_tiles_shared_plane>(56, 8,
            (nameof(khaoz_tiles_shared_plane.layers), 0),
            (nameof(khaoz_tiles_shared_plane.coverage), 48),
            (nameof(khaoz_tiles_shared_plane.presence), 49),
            (nameof(khaoz_tiles_shared_plane.reserved), 50));
        CheckLayout<khaoz_tiles_layer_counts>(24, 8,
            (nameof(khaoz_tiles_layer_counts.buffers), 0),
            (nameof(khaoz_tiles_layer_counts.bytes), 8),
            (nameof(khaoz_tiles_layer_counts.holders), 16));
        CheckVocabulary<khaoz_tiles_block_kind>(4, "3c12f6bf6bf1e8cf0abbe95b5b411403196ceabdb0c3bc1b5859f0c0e31055be");
        Assert.Equal(uint.MaxValue, KHAOZ_TILES_NO_TEXT);
        CheckLayout<khaoz_tiles_text_place>(8, 4,
            (nameof(khaoz_tiles_text_place.offset), 0),
            (nameof(khaoz_tiles_text_place.length), 4));
        CheckLayout<khaoz_tiles_object_slot>(40, 8,
            (nameof(khaoz_tiles_object_slot.id), 0),
            (nameof(khaoz_tiles_object_slot.x), 8),
            (nameof(khaoz_tiles_object_slot.z), 12),
            (nameof(khaoz_tiles_object_slot.plane), 16),
            (nameof(khaoz_tiles_object_slot.rotation), 20),
            (nameof(khaoz_tiles_object_slot.archetype), 24),
            (nameof(khaoz_tiles_object_slot.tags), 32));
        CheckLayout<khaoz_tiles_marker_slot>(28, 4,
            (nameof(khaoz_tiles_marker_slot.x), 0),
            (nameof(khaoz_tiles_marker_slot.z), 4),
            (nameof(khaoz_tiles_marker_slot.plane), 8),
            (nameof(khaoz_tiles_marker_slot.name), 12),
            (nameof(khaoz_tiles_marker_slot.tags), 20));
        CheckLayout<khaoz_tiles_patch_region>(56, 8,
            (nameof(khaoz_tiles_patch_region.rx), 0),
            (nameof(khaoz_tiles_patch_region.rz), 4),
            (nameof(khaoz_tiles_patch_region.rows), 8),
            (nameof(khaoz_tiles_patch_region.canonical), 16),
            (nameof(khaoz_tiles_patch_region.row_bytes), 24),
            (nameof(khaoz_tiles_patch_region.canonical_bytes), 28),
            (nameof(khaoz_tiles_patch_region.ordinal), 32),
            (nameof(khaoz_tiles_patch_region.action), 36),
            (nameof(khaoz_tiles_patch_region.source_action), 37),
            (nameof(khaoz_tiles_patch_region.cause), 38),
            (nameof(khaoz_tiles_patch_region.reserved), 39),
            (nameof(khaoz_tiles_patch_region.planes), 40),
            (nameof(khaoz_tiles_patch_region.plane_count), 48),
            (nameof(khaoz_tiles_patch_region.reserved2), 52));
        CheckLayout<khaoz_tiles_patch_desc>(80, 8,
            (nameof(khaoz_tiles_patch_desc.byte_size), 0),
            (nameof(khaoz_tiles_patch_desc.abi_version), 4),
            (nameof(khaoz_tiles_patch_desc.lineage), 8),
            (nameof(khaoz_tiles_patch_desc.expected_base), 16),
            (nameof(khaoz_tiles_patch_desc.prior_binding), 24),
            (nameof(khaoz_tiles_patch_desc.header), 32),
            (nameof(khaoz_tiles_patch_desc.catalog), 40),
            (nameof(khaoz_tiles_patch_desc.regions), 48),
            (nameof(khaoz_tiles_patch_desc.header_bytes), 56),
            (nameof(khaoz_tiles_patch_desc.catalog_bytes), 60),
            (nameof(khaoz_tiles_patch_desc.region_count), 64),
            (nameof(khaoz_tiles_patch_desc.tag), 68),
            (nameof(khaoz_tiles_patch_desc.all_residents), 69),
            (nameof(khaoz_tiles_patch_desc.catalog_action), 70),
            (nameof(khaoz_tiles_patch_desc.catalog_covered), 71),
            (nameof(khaoz_tiles_patch_desc.has_order_cause), 72),
            (nameof(khaoz_tiles_patch_desc.order_cause), 73),
            (nameof(khaoz_tiles_patch_desc.reserved), 74));
        CheckLayout<khaoz_tiles_publication_info>(32, 8,
            (nameof(khaoz_tiles_publication_info.lineage), 0),
            (nameof(khaoz_tiles_publication_info.generation), 8),
            (nameof(khaoz_tiles_publication_info.binding), 16),
            (nameof(khaoz_tiles_publication_info.selection), 24),
            (nameof(khaoz_tiles_publication_info.reserved), 28));
        CheckLayout<khaoz_tiles_requirement>(48, 8,
            (nameof(khaoz_tiles_requirement.byte_size), 0),
            (nameof(khaoz_tiles_requirement.abi_version), 4),
            (nameof(khaoz_tiles_requirement.context), 8),
            (nameof(khaoz_tiles_requirement.rx), 32),
            (nameof(khaoz_tiles_requirement.rz), 36),
            (nameof(khaoz_tiles_requirement.plane), 40),
            (nameof(khaoz_tiles_requirement.operation), 44),
            (nameof(khaoz_tiles_requirement.layers), 45),
            (nameof(khaoz_tiles_requirement.objects), 46),
            (nameof(khaoz_tiles_requirement.markers), 47));
        CheckLayout<khaoz_tiles_admission_result>(16, 8,
            (nameof(khaoz_tiles_admission_result.generation), 0),
            (nameof(khaoz_tiles_admission_result.membership), 8),
            (nameof(khaoz_tiles_admission_result.admitted), 12),
            (nameof(khaoz_tiles_admission_result.canonical_valid), 13),
            (nameof(khaoz_tiles_admission_result.reserved), 14));
        CheckLayout<khaoz_tiles_product_outcome>(24, 4,
            (nameof(khaoz_tiles_product_outcome.kind), 0),
            (nameof(khaoz_tiles_product_outcome.parameter), 1),
            (nameof(khaoz_tiles_product_outcome.field), 2),
            (nameof(khaoz_tiles_product_outcome.reserved), 3),
            (nameof(khaoz_tiles_product_outcome.presence), 4),
            (nameof(khaoz_tiles_product_outcome.rx), 8),
            (nameof(khaoz_tiles_product_outcome.rz), 12),
            (nameof(khaoz_tiles_product_outcome.plane), 16),
            (nameof(khaoz_tiles_product_outcome.index), 20));
        CheckLayout<khaoz_tiles_map_region>(24, 8,
            (nameof(khaoz_tiles_map_region.key), 0),
            (nameof(khaoz_tiles_map_region.flags), 8),
            (nameof(khaoz_tiles_map_region.flag_count), 16),
            (nameof(khaoz_tiles_map_region.action), 20),
            (nameof(khaoz_tiles_map_region.reserved), 21));
        CheckLayout<khaoz_tiles_map_patch>(56, 8,
            (nameof(khaoz_tiles_map_patch.byte_size), 0),
            (nameof(khaoz_tiles_map_patch.abi_version), 4),
            (nameof(khaoz_tiles_map_patch.lineage), 8),
            (nameof(khaoz_tiles_map_patch.expected_base), 16),
            (nameof(khaoz_tiles_map_patch.regions), 24),
            (nameof(khaoz_tiles_map_patch.order), 32),
            (nameof(khaoz_tiles_map_patch.region_count), 40),
            (nameof(khaoz_tiles_map_patch.order_count), 44),
            (nameof(khaoz_tiles_map_patch.plane_count), 48),
            (nameof(khaoz_tiles_map_patch.reserved), 52));
        CheckLayout<khaoz_tiles_map_buffers>(24, 8,
            (nameof(khaoz_tiles_map_buffers.keys), 0),
            (nameof(khaoz_tiles_map_buffers.flags), 8),
            (nameof(khaoz_tiles_map_buffers.key_capacity), 16),
            (nameof(khaoz_tiles_map_buffers.flag_capacity), 20));
        CheckLayout<khaoz_tiles_map_counts>(20, 4,
            (nameof(khaoz_tiles_map_counts.plane_count), 0),
            (nameof(khaoz_tiles_map_counts.keys_written), 4),
            (nameof(khaoz_tiles_map_counts.keys_required), 8),
            (nameof(khaoz_tiles_map_counts.flags_written), 12),
            (nameof(khaoz_tiles_map_counts.flags_required), 16));
        CheckLayout<khaoz_tiles_tile_rect>(16, 4,
            (nameof(khaoz_tiles_tile_rect.x), 0),
            (nameof(khaoz_tiles_tile_rect.z), 4),
            (nameof(khaoz_tiles_tile_rect.width), 8),
            (nameof(khaoz_tiles_tile_rect.height), 12));
        CheckLayout<khaoz_tiles_collision_request>(64, 8,
            (nameof(khaoz_tiles_collision_request.byte_size), 0),
            (nameof(khaoz_tiles_collision_request.abi_version), 4),
            (nameof(khaoz_tiles_collision_request.prior_map), 8),
            (nameof(khaoz_tiles_collision_request.prior_context), 16),
            (nameof(khaoz_tiles_collision_request.dirty), 40),
            (nameof(khaoz_tiles_collision_request.plane), 56),
            (nameof(khaoz_tiles_collision_request.mode), 60),
            (nameof(khaoz_tiles_collision_request.reserved), 61));
        CheckLayout<khaoz_tiles_collision_region>(16, 4,
            (nameof(khaoz_tiles_collision_region.key), 0),
            (nameof(khaoz_tiles_collision_region.flag_offset), 8),
            (nameof(khaoz_tiles_collision_region.flag_count), 12));
        CheckLayout<khaoz_tiles_collision_operation>(12, 4,
            (nameof(khaoz_tiles_collision_operation.key), 0),
            (nameof(khaoz_tiles_collision_operation.action), 8),
            (nameof(khaoz_tiles_collision_operation.reserved), 9));
        CheckLayout<khaoz_tiles_collision_buffers>(40, 8,
            (nameof(khaoz_tiles_collision_buffers.regions), 0),
            (nameof(khaoz_tiles_collision_buffers.flags), 8),
            (nameof(khaoz_tiles_collision_buffers.operations), 16),
            (nameof(khaoz_tiles_collision_buffers.region_capacity), 24),
            (nameof(khaoz_tiles_collision_buffers.flag_capacity), 28),
            (nameof(khaoz_tiles_collision_buffers.operation_capacity), 32),
            (nameof(khaoz_tiles_collision_buffers.reserved), 36));
        CheckLayout<khaoz_tiles_collision_counts>(28, 4,
            (nameof(khaoz_tiles_collision_counts.plane_count), 0),
            (nameof(khaoz_tiles_collision_counts.regions_written), 4),
            (nameof(khaoz_tiles_collision_counts.regions_required), 8),
            (nameof(khaoz_tiles_collision_counts.flags_written), 12),
            (nameof(khaoz_tiles_collision_counts.flags_required), 16),
            (nameof(khaoz_tiles_collision_counts.operations_written), 20),
            (nameof(khaoz_tiles_collision_counts.operations_required), 24));
        CheckVocabulary<khaoz_tiles_collision_mode>(2, "ffb7cee27fedcf1bce6e9b970bc3d468a32562b796a433be76efe3b6934d3a49");
        CheckLayout<khaoz_tiles_path_request>(64, 8,
            (nameof(khaoz_tiles_path_request.byte_size), 0),
            (nameof(khaoz_tiles_path_request.abi_version), 4),
            (nameof(khaoz_tiles_path_request.goals), 8),
            (nameof(khaoz_tiles_path_request.goal_count), 16),
            (nameof(khaoz_tiles_path_request.plane), 20),
            (nameof(khaoz_tiles_path_request.start), 24),
            (nameof(khaoz_tiles_path_request.goal), 36),
            (nameof(khaoz_tiles_path_request.agent_size), 48),
            (nameof(khaoz_tiles_path_request.radius), 52),
            (nameof(khaoz_tiles_path_request.mode), 56),
            (nameof(khaoz_tiles_path_request.reserved), 57));
        CheckLayout<khaoz_tiles_plane_tile>(8, 4,
            (nameof(khaoz_tiles_plane_tile.x), 0),
            (nameof(khaoz_tiles_plane_tile.z), 4));
        CheckLayout<khaoz_tiles_path_record>(48, 8,
            (nameof(khaoz_tiles_path_record.search), 0),
            (nameof(khaoz_tiles_path_record.plane), 8),
            (nameof(khaoz_tiles_path_record.start), 12),
            (nameof(khaoz_tiles_path_record.origin), 20),
            (nameof(khaoz_tiles_path_record.endpoint), 28),
            (nameof(khaoz_tiles_path_record.side), 36),
            (nameof(khaoz_tiles_path_record.length), 40),
            (nameof(khaoz_tiles_path_record.reserved), 44));
        CheckLayout<khaoz_tiles_path_requirements>(16, 4,
            (nameof(khaoz_tiles_path_requirements.distances), 0),
            (nameof(khaoz_tiles_path_requirements.parents), 4),
            (nameof(khaoz_tiles_path_requirements.queue), 8),
            (nameof(khaoz_tiles_path_requirements.goal_cells), 12));
        CheckLayout<khaoz_tiles_path_workspace>(120, 8,
            (nameof(khaoz_tiles_path_workspace.byte_size), 0),
            (nameof(khaoz_tiles_path_workspace.abi_version), 4),
            (nameof(khaoz_tiles_path_workspace.distances), 8),
            (nameof(khaoz_tiles_path_workspace.parents), 16),
            (nameof(khaoz_tiles_path_workspace.queue), 24),
            (nameof(khaoz_tiles_path_workspace.goal_cells), 32),
            (nameof(khaoz_tiles_path_workspace.distance_capacity), 40),
            (nameof(khaoz_tiles_path_workspace.parent_capacity), 44),
            (nameof(khaoz_tiles_path_workspace.queue_capacity), 48),
            (nameof(khaoz_tiles_path_workspace.goal_cell_capacity), 52),
            (nameof(khaoz_tiles_path_workspace.active), 56),
            (nameof(khaoz_tiles_path_workspace.used), 104));
        CheckLayout<khaoz_tiles_path_result>(72, 8,
            (nameof(khaoz_tiles_path_result.path), 0),
            (nameof(khaoz_tiles_path_result.expanded_cells), 48),
            (nameof(khaoz_tiles_path_result.goal_index), 56),
            (nameof(khaoz_tiles_path_result.searches), 60),
            (nameof(khaoz_tiles_path_result.reached), 64),
            (nameof(khaoz_tiles_path_result.reserved), 65));
        CheckLayout<khaoz_tiles_path_buffers>(16, 8,
            (nameof(khaoz_tiles_path_buffers.steps), 0),
            (nameof(khaoz_tiles_path_buffers.step_capacity), 8),
            (nameof(khaoz_tiles_path_buffers.reserved), 12));
        CheckLayout<khaoz_tiles_path_counts>(8, 4,
            (nameof(khaoz_tiles_path_counts.steps_written), 0),
            (nameof(khaoz_tiles_path_counts.steps_required), 4));
        CheckVocabulary<khaoz_tiles_path_mode>(2, "fccf91fed09bf0a83f5dd96330019b9e724fb87a13bbff72557ba3ae9e30b57f");
        CheckVocabulary<khaoz_tiles_outcome_kind>(5, "b1574bb1c0c57190e26f295c99073b22fbf3dd23c6dd3f5158108e3d7ffb878b");
        CheckVocabulary<khaoz_tiles_outcome_parameter>(9, "6033aa164c1f40b5a9b93b0f6449f8f470511efa74b18d88a332672235824950");
        CheckVocabulary<khaoz_tiles_outcome_field>(11, "b2aef639d1e8c4171846f3d0d280f2396abe31206bfb595e07ca751b284797fa");
        CheckVocabulary<khaoz_tiles_collider_kind>(2, "91b46a86f33b3d21add2512f8bd0aade5d08ba28116773f6339537ab96be712a");
        CheckVocabulary<khaoz_tiles_outcome_presence>(3, "1b2c0b7d10cd3d57ebbf72313996a95c7a9727e13d3aa1854c8078fb8697d116");
        CheckLayout<khaoz_tiles_tile_coord>(12, 4,
            (nameof(khaoz_tiles_tile_coord.x), 0),
            (nameof(khaoz_tiles_tile_coord.z), 4),
            (nameof(khaoz_tiles_tile_coord.plane), 8));
        CheckLayout<khaoz_tiles_corner_sample>(24, 4,
            (nameof(khaoz_tiles_corner_sample.height_cm), 0),
            (nameof(khaoz_tiles_corner_sample.source_cm), 2),
            (nameof(khaoz_tiles_corner_sample.height_metres), 4),
            (nameof(khaoz_tiles_corner_sample.owner), 8),
            (nameof(khaoz_tiles_corner_sample.source_plane), 16),
            (nameof(khaoz_tiles_corner_sample.has_owner), 20),
            (nameof(khaoz_tiles_corner_sample.authored), 21),
            (nameof(khaoz_tiles_corner_sample.reserved), 22));
        CheckLayout<khaoz_tiles_corner_result>(92, 4,
            (nameof(khaoz_tiles_corner_result.legacy), 0),
            (nameof(khaoz_tiles_corner_result.strict), 24),
            (nameof(khaoz_tiles_corner_result.inspected), 48),
            (nameof(khaoz_tiles_corner_result.blocking_owner), 80),
            (nameof(khaoz_tiles_corner_result.inspected_count), 88),
            (nameof(khaoz_tiles_corner_result.availability), 89),
            (nameof(khaoz_tiles_corner_result.reserved), 90));
        CheckLayout<khaoz_tiles_height_request>(20, 4,
            (nameof(khaoz_tiles_height_request.byte_size), 0),
            (nameof(khaoz_tiles_height_request.abi_version), 4),
            (nameof(khaoz_tiles_height_request.world_x), 8),
            (nameof(khaoz_tiles_height_request.world_z), 12),
            (nameof(khaoz_tiles_height_request.plane), 16));
        CheckLayout<khaoz_tiles_height_result>(8, 4,
            (nameof(khaoz_tiles_height_result.height_metres), 0),
            (nameof(khaoz_tiles_height_result.found), 4),
            (nameof(khaoz_tiles_height_result.reserved), 5));
        CheckLayout<khaoz_tiles_vec3>(12, 4,
            (nameof(khaoz_tiles_vec3.x), 0),
            (nameof(khaoz_tiles_vec3.y), 4),
            (nameof(khaoz_tiles_vec3.z), 8));
        CheckLayout<khaoz_tiles_ray_request>(40, 4,
            (nameof(khaoz_tiles_ray_request.byte_size), 0),
            (nameof(khaoz_tiles_ray_request.abi_version), 4),
            (nameof(khaoz_tiles_ray_request.plane), 8),
            (nameof(khaoz_tiles_ray_request.origin), 12),
            (nameof(khaoz_tiles_ray_request.direction), 24),
            (nameof(khaoz_tiles_ray_request.max_metres), 36));
        CheckLayout<khaoz_tiles_ray_hit>(32, 4,
            (nameof(khaoz_tiles_ray_hit.tile), 0),
            (nameof(khaoz_tiles_ray_hit.point), 12),
            (nameof(khaoz_tiles_ray_hit.distance_metres), 24),
            (nameof(khaoz_tiles_ray_hit.found), 28),
            (nameof(khaoz_tiles_ray_hit.reserved), 29));
        CheckLayout<khaoz_tiles_corner_range>(28, 4,
            (nameof(khaoz_tiles_corner_range.byte_size), 0),
            (nameof(khaoz_tiles_corner_range.abi_version), 4),
            (nameof(khaoz_tiles_corner_range.plane), 8),
            (nameof(khaoz_tiles_corner_range.x0), 12),
            (nameof(khaoz_tiles_corner_range.x1), 16),
            (nameof(khaoz_tiles_corner_range.z0), 20),
            (nameof(khaoz_tiles_corner_range.z1), 24));
        CheckLayout<khaoz_tiles_yaw_desc>(16, 4,
            (nameof(khaoz_tiles_yaw_desc.byte_size), 0),
            (nameof(khaoz_tiles_yaw_desc.abi_version), 4),
            (nameof(khaoz_tiles_yaw_desc.rotation), 8),
            (nameof(khaoz_tiles_yaw_desc.yaw_offset_degrees), 12));
        CheckLayout<khaoz_tiles_placement_desc>(60, 4,
            (nameof(khaoz_tiles_placement_desc.byte_size), 0),
            (nameof(khaoz_tiles_placement_desc.abi_version), 4),
            (nameof(khaoz_tiles_placement_desc.region), 8),
            (nameof(khaoz_tiles_placement_desc.object_slot), 16),
            (nameof(khaoz_tiles_placement_desc.anchor_tile), 20),
            (nameof(khaoz_tiles_placement_desc.size_x), 32),
            (nameof(khaoz_tiles_placement_desc.size_z), 36),
            (nameof(khaoz_tiles_placement_desc.rotation), 40),
            (nameof(khaoz_tiles_placement_desc.yaw_offset_degrees), 44),
            (nameof(khaoz_tiles_placement_desc.origin_x), 48),
            (nameof(khaoz_tiles_placement_desc.origin_z), 52),
            (nameof(khaoz_tiles_placement_desc.mode), 56),
            (nameof(khaoz_tiles_placement_desc.reserved), 57));
        CheckLayout<khaoz_tiles_placement_row>(160, 8,
            (nameof(khaoz_tiles_placement_row.object_id), 0),
            (nameof(khaoz_tiles_placement_row.region), 8),
            (nameof(khaoz_tiles_placement_row.object_slot), 16),
            (nameof(khaoz_tiles_placement_row.anchor_tile), 20),
            (nameof(khaoz_tiles_placement_row.rotation), 32),
            (nameof(khaoz_tiles_placement_row.rotated_size_x), 36),
            (nameof(khaoz_tiles_placement_row.rotated_size_z), 40),
            (nameof(khaoz_tiles_placement_row.yaw_radians), 44),
            (nameof(khaoz_tiles_placement_row.cos_yaw), 48),
            (nameof(khaoz_tiles_placement_row.sin_yaw), 52),
            (nameof(khaoz_tiles_placement_row.anchor), 56),
            (nameof(khaoz_tiles_placement_row.anchor_local_x), 68),
            (nameof(khaoz_tiles_placement_row.anchor_local_z), 72),
            (nameof(khaoz_tiles_placement_row.local_to_world), 76),
            (nameof(khaoz_tiles_placement_row.orientation), 140),
            (nameof(khaoz_tiles_placement_row.has_object), 156),
            (nameof(khaoz_tiles_placement_row.resolved), 157),
            (nameof(khaoz_tiles_placement_row.roof), 158),
            (nameof(khaoz_tiles_placement_row.reserved), 159));
        CheckVocabulary<khaoz_tiles_placement_mode>(2, "58fe8c32be2ccc1c5db2e0e3af36971771ee0c6aff78581497c4f2d4ced25006");
        CheckLayout<khaoz_tiles_text_range>(12, 4,
            (nameof(khaoz_tiles_text_range.offset_bytes), 0),
            (nameof(khaoz_tiles_text_range.length_bytes), 4),
            (nameof(khaoz_tiles_text_range.present), 8),
            (nameof(khaoz_tiles_text_range.reserved), 9));
        CheckLayout<khaoz_tiles_walk_row>(120, 8,
            (nameof(khaoz_tiles_walk_row.object_id), 0),
            (nameof(khaoz_tiles_walk_row.region), 8),
            (nameof(khaoz_tiles_walk_row.plane), 16),
            (nameof(khaoz_tiles_walk_row.object_slot), 20),
            (nameof(khaoz_tiles_walk_row.surface_slot), 24),
            (nameof(khaoz_tiles_walk_row.archetype_key), 28),
            (nameof(khaoz_tiles_walk_row.anchor_tile), 40),
            (nameof(khaoz_tiles_walk_row.rotated_size_x), 52),
            (nameof(khaoz_tiles_walk_row.rotated_size_z), 56),
            (nameof(khaoz_tiles_walk_row.mesh_min_x), 60),
            (nameof(khaoz_tiles_walk_row.mesh_max_x), 64),
            (nameof(khaoz_tiles_walk_row.mesh_min_z), 68),
            (nameof(khaoz_tiles_walk_row.mesh_max_z), 72),
            (nameof(khaoz_tiles_walk_row.anchor_local_x), 76),
            (nameof(khaoz_tiles_walk_row.anchor_local_z), 80),
            (nameof(khaoz_tiles_walk_row.legacy_world_x), 84),
            (nameof(khaoz_tiles_walk_row.legacy_world_z), 88),
            (nameof(khaoz_tiles_walk_row.anchor_y), 92),
            (nameof(khaoz_tiles_walk_row.local_height), 96),
            (nameof(khaoz_tiles_walk_row.top_y), 100),
            (nameof(khaoz_tiles_walk_row.cos_yaw), 104),
            (nameof(khaoz_tiles_walk_row.sin_yaw), 108),
            (nameof(khaoz_tiles_walk_row.roof), 112),
            (nameof(khaoz_tiles_walk_row.valid), 113),
            (nameof(khaoz_tiles_walk_row.reserved), 114));
        CheckLayout<khaoz_tiles_walk_buffers>(24, 8,
            (nameof(khaoz_tiles_walk_buffers.rows), 0),
            (nameof(khaoz_tiles_walk_buffers.text), 8),
            (nameof(khaoz_tiles_walk_buffers.row_capacity), 16),
            (nameof(khaoz_tiles_walk_buffers.text_capacity), 20));
        CheckLayout<khaoz_tiles_walk_counts>(16, 4,
            (nameof(khaoz_tiles_walk_counts.rows_written), 0),
            (nameof(khaoz_tiles_walk_counts.rows_required), 4),
            (nameof(khaoz_tiles_walk_counts.text_written), 8),
            (nameof(khaoz_tiles_walk_counts.text_required), 12));
        CheckLayout<khaoz_tiles_box>(28, 4,
            (nameof(khaoz_tiles_box.min_x), 0),
            (nameof(khaoz_tiles_box.max_x), 4),
            (nameof(khaoz_tiles_box.min_y), 8),
            (nameof(khaoz_tiles_box.max_y), 12),
            (nameof(khaoz_tiles_box.min_z), 16),
            (nameof(khaoz_tiles_box.max_z), 20),
            (nameof(khaoz_tiles_box.yaw_degrees), 24));
        CheckLayout<khaoz_tiles_box_request>(84, 4,
            (nameof(khaoz_tiles_box_request.byte_size), 0),
            (nameof(khaoz_tiles_box_request.abi_version), 4),
            (nameof(khaoz_tiles_box_request.region), 8),
            (nameof(khaoz_tiles_box_request.object_slot), 16),
            (nameof(khaoz_tiles_box_request.box_slot), 20),
            (nameof(khaoz_tiles_box_request.anchor_tile), 24),
            (nameof(khaoz_tiles_box_request.size_x), 36),
            (nameof(khaoz_tiles_box_request.size_z), 40),
            (nameof(khaoz_tiles_box_request.rotation), 44),
            (nameof(khaoz_tiles_box_request.yaw_offset_degrees), 48),
            (nameof(khaoz_tiles_box_request.box), 52),
            (nameof(khaoz_tiles_box_request.mode), 80),
            (nameof(khaoz_tiles_box_request.reserved), 81));
        CheckLayout<khaoz_tiles_placed_box>(88, 8,
            (nameof(khaoz_tiles_placed_box.object_id), 0),
            (nameof(khaoz_tiles_placed_box.region), 8),
            (nameof(khaoz_tiles_placed_box.plane), 16),
            (nameof(khaoz_tiles_placed_box.object_slot), 20),
            (nameof(khaoz_tiles_placed_box.box_slot), 24),
            (nameof(khaoz_tiles_placed_box.centre), 28),
            (nameof(khaoz_tiles_placed_box.half_extents), 40),
            (nameof(khaoz_tiles_placed_box.bottom), 52),
            (nameof(khaoz_tiles_placed_box.top), 56),
            (nameof(khaoz_tiles_placed_box.yaw_degrees), 60),
            (nameof(khaoz_tiles_placed_box.orientation), 64),
            (nameof(khaoz_tiles_placed_box.found), 80),
            (nameof(khaoz_tiles_placed_box.reserved), 81));
        CheckLayout<khaoz_tiles_box_buffers>(16, 8,
            (nameof(khaoz_tiles_box_buffers.boxes), 0),
            (nameof(khaoz_tiles_box_buffers.box_capacity), 8),
            (nameof(khaoz_tiles_box_buffers.reserved), 12));
        CheckLayout<khaoz_tiles_box_counts>(8, 4,
            (nameof(khaoz_tiles_box_counts.boxes_written), 0),
            (nameof(khaoz_tiles_box_counts.boxes_required), 4));
        CheckLayout<khaoz_tiles_authored_row>(72, 8,
            (nameof(khaoz_tiles_authored_row.object_id), 0),
            (nameof(khaoz_tiles_authored_row.region), 8),
            (nameof(khaoz_tiles_authored_row.plane), 16),
            (nameof(khaoz_tiles_authored_row.object_slot), 20),
            (nameof(khaoz_tiles_authored_row.part_slot), 24),
            (nameof(khaoz_tiles_authored_row.centre), 28),
            (nameof(khaoz_tiles_authored_row.half_extents), 40),
            (nameof(khaoz_tiles_authored_row.orientation), 52),
            (nameof(khaoz_tiles_authored_row.kind), 68),
            (nameof(khaoz_tiles_authored_row.reserved), 69));
        CheckLayout<khaoz_tiles_authored_buffers>(24, 8,
            (nameof(khaoz_tiles_authored_buffers.boxes), 0),
            (nameof(khaoz_tiles_authored_buffers.decks), 8),
            (nameof(khaoz_tiles_authored_buffers.box_capacity), 16),
            (nameof(khaoz_tiles_authored_buffers.deck_capacity), 20));
        CheckLayout<khaoz_tiles_authored_counts>(16, 4,
            (nameof(khaoz_tiles_authored_counts.boxes_written), 0),
            (nameof(khaoz_tiles_authored_counts.boxes_required), 4),
            (nameof(khaoz_tiles_authored_counts.decks_written), 8),
            (nameof(khaoz_tiles_authored_counts.decks_required), 12));
        CheckVocabulary<khaoz_tiles_mask_mode>(2, "2fd65e9a7925797e41610ffc4fd35e4675edaa3130c2bde14287442533c42499");
        CheckLayout<khaoz_tiles_mask_desc>(32, 8,
            (nameof(khaoz_tiles_mask_desc.byte_size), 0),
            (nameof(khaoz_tiles_mask_desc.abi_version), 4),
            (nameof(khaoz_tiles_mask_desc.cells), 8),
            (nameof(khaoz_tiles_mask_desc.cell_count), 16),
            (nameof(khaoz_tiles_mask_desc.width), 20),
            (nameof(khaoz_tiles_mask_desc.height), 24),
            (nameof(khaoz_tiles_mask_desc.reserved), 28));
        CheckLayout<khaoz_tiles_water_rectangle>(16, 4,
            (nameof(khaoz_tiles_water_rectangle.x), 0),
            (nameof(khaoz_tiles_water_rectangle.z), 4),
            (nameof(khaoz_tiles_water_rectangle.width), 8),
            (nameof(khaoz_tiles_water_rectangle.height), 12));
        CheckLayout<khaoz_tiles_water_body>(16, 4,
            (nameof(khaoz_tiles_water_body.surface_y_metres), 0),
            (nameof(khaoz_tiles_water_body.rectangle_offset), 4),
            (nameof(khaoz_tiles_water_body.rectangle_count), 8),
            (nameof(khaoz_tiles_water_body.has_surface), 12),
            (nameof(khaoz_tiles_water_body.reserved), 13));
        CheckLayout<khaoz_tiles_water_buffers>(24, 8,
            (nameof(khaoz_tiles_water_buffers.bodies), 0),
            (nameof(khaoz_tiles_water_buffers.rectangles), 8),
            (nameof(khaoz_tiles_water_buffers.body_capacity), 16),
            (nameof(khaoz_tiles_water_buffers.rectangle_capacity), 20));
        CheckLayout<khaoz_tiles_water_counts>(16, 4,
            (nameof(khaoz_tiles_water_counts.bodies_written), 0),
            (nameof(khaoz_tiles_water_counts.bodies_required), 4),
            (nameof(khaoz_tiles_water_counts.rectangles_written), 8),
            (nameof(khaoz_tiles_water_counts.rectangles_required), 12));
        CheckVocabulary<khaoz_tiles_clearance_demand>(2, "1ffb919b80cf1c217f1f6fd220e34c530e947f4343cf6caf09d542c44dda0384");
        CheckLayout<khaoz_tiles_clearance_input>(20, 4,
            (nameof(khaoz_tiles_clearance_input.ordinal), 0),
            (nameof(khaoz_tiles_clearance_input.demand), 4),
            (nameof(khaoz_tiles_clearance_input.reserved), 5),
            (nameof(khaoz_tiles_clearance_input.mesh_ref), 8));
        CheckLayout<khaoz_tiles_clearance_input_buffers>(24, 8,
            (nameof(khaoz_tiles_clearance_input_buffers.rows), 0),
            (nameof(khaoz_tiles_clearance_input_buffers.text), 8),
            (nameof(khaoz_tiles_clearance_input_buffers.row_capacity), 16),
            (nameof(khaoz_tiles_clearance_input_buffers.text_capacity), 20));
        CheckLayout<khaoz_tiles_clearance_input_counts>(16, 4,
            (nameof(khaoz_tiles_clearance_input_counts.rows_written), 0),
            (nameof(khaoz_tiles_clearance_input_counts.rows_required), 4),
            (nameof(khaoz_tiles_clearance_input_counts.text_written), 8),
            (nameof(khaoz_tiles_clearance_input_counts.text_required), 12));
        CheckVocabulary<khaoz_tiles_acquisition>(4, "4957ddf0dcccb02e69c5fc9360271ba2b557026b2acd64809c7cd2a5b89d0b5a");
        CheckVocabulary<khaoz_tiles_clearance_issue_code>(3, "269548c39b9179427d9f8137806c46d4bb55b631f4a3d7242ba725c9a8793007");
        CheckVocabulary<khaoz_tiles_clearance_side>(2, "7e0f4f8ce5982fc2236910b6ea02420168452c4fffe9d8bf4dc041eb9d39f47d");
        CheckVocabulary<khaoz_tiles_clearance_mesh_failure>(10, "9764aa51a2b536085c67206ff0bd38fa2f81f0ad62e236cd834855e82fd1d715");
        CheckVocabulary<khaoz_tiles_clearance_issue_presence>(4, "c45df4ee7862c425628858c99651cb6034e104a1b9317ba876d7cbb5c8500b81");
        CheckVocabulary<khaoz_tiles_clearance_fatal>(4, "70d41d6d2d3cae30742ed47e5ca7c13335fecb593aad6a23b8c3568f906e9767");
        CheckLayout<khaoz_tiles_clearance_mesh_desc>(40, 8,
            (nameof(khaoz_tiles_clearance_mesh_desc.byte_size), 0), (nameof(khaoz_tiles_clearance_mesh_desc.abi_version), 4),
            (nameof(khaoz_tiles_clearance_mesh_desc.positions), 8), (nameof(khaoz_tiles_clearance_mesh_desc.indices), 16),
            (nameof(khaoz_tiles_clearance_mesh_desc.position_count), 24), (nameof(khaoz_tiles_clearance_mesh_desc.index_count), 28),
            (nameof(khaoz_tiles_clearance_mesh_desc.ordinal), 32), (nameof(khaoz_tiles_clearance_mesh_desc.outcome), 36),
            (nameof(khaoz_tiles_clearance_mesh_desc.reserved), 37));
        CheckLayout<khaoz_tiles_clearance_math>(12, 4,
            (nameof(khaoz_tiles_clearance_math.byte_size), 0), (nameof(khaoz_tiles_clearance_math.abi_version), 4),
            (nameof(khaoz_tiles_clearance_math.fused_steps), 8), (nameof(khaoz_tiles_clearance_math.sse_inverse), 9),
            (nameof(khaoz_tiles_clearance_math.reserved), 10));
        CheckLayout<khaoz_tiles_clearance_object>(32, 8,
            (nameof(khaoz_tiles_clearance_object.id), 0), (nameof(khaoz_tiles_clearance_object.tile), 8),
            (nameof(khaoz_tiles_clearance_object.archetype), 20));
        CheckLayout<khaoz_tiles_clearance_issue>(144, 8,
            (nameof(khaoz_tiles_clearance_issue.code), 0), (nameof(khaoz_tiles_clearance_issue.side), 1),
            (nameof(khaoz_tiles_clearance_issue.mesh_failure), 2), (nameof(khaoz_tiles_clearance_issue.presence), 3),
            (nameof(khaoz_tiles_clearance_issue.tag_offset), 4), (nameof(khaoz_tiles_clearance_issue.tag_count), 8),
            (nameof(khaoz_tiles_clearance_issue.resource), 12), (nameof(khaoz_tiles_clearance_issue.element), 16),
            (nameof(khaoz_tiles_clearance_issue.depth), 20), (nameof(khaoz_tiles_clearance_issue.requested_cells), 24),
            (nameof(khaoz_tiles_clearance_issue.rule), 32), (nameof(khaoz_tiles_clearance_issue.piece), 44),
            (nameof(khaoz_tiles_clearance_issue.mesh_ref), 56), (nameof(khaoz_tiles_clearance_issue.region), 68),
            (nameof(khaoz_tiles_clearance_issue.reserved), 76), (nameof(khaoz_tiles_clearance_issue.subject), 80),
            (nameof(khaoz_tiles_clearance_issue.obstacle), 112));
        CheckLayout<khaoz_tiles_clearance_failure>(56, 8,
            (nameof(khaoz_tiles_clearance_failure.object_id), 0), (nameof(khaoz_tiles_clearance_failure.region), 8),
            (nameof(khaoz_tiles_clearance_failure.slot), 16), (nameof(khaoz_tiles_clearance_failure.plane), 20),
            (nameof(khaoz_tiles_clearance_failure.resource), 24), (nameof(khaoz_tiles_clearance_failure.kind), 28),
            (nameof(khaoz_tiles_clearance_failure.reserved), 29), (nameof(khaoz_tiles_clearance_failure.outcome), 32));
        CheckLayout<khaoz_tiles_clearance_issue_buffers>(40, 8,
            (nameof(khaoz_tiles_clearance_issue_buffers.rows), 0), (nameof(khaoz_tiles_clearance_issue_buffers.tags), 8),
            (nameof(khaoz_tiles_clearance_issue_buffers.text), 16), (nameof(khaoz_tiles_clearance_issue_buffers.row_capacity), 24),
            (nameof(khaoz_tiles_clearance_issue_buffers.tag_capacity), 28), (nameof(khaoz_tiles_clearance_issue_buffers.text_capacity), 32),
            (nameof(khaoz_tiles_clearance_issue_buffers.reserved), 36));
        CheckLayout<khaoz_tiles_clearance_issue_counts>(80, 8,
            (nameof(khaoz_tiles_clearance_issue_counts.rows_written), 0), (nameof(khaoz_tiles_clearance_issue_counts.rows_required), 4),
            (nameof(khaoz_tiles_clearance_issue_counts.tags_written), 8), (nameof(khaoz_tiles_clearance_issue_counts.tags_required), 12),
            (nameof(khaoz_tiles_clearance_issue_counts.text_written), 16), (nameof(khaoz_tiles_clearance_issue_counts.text_required), 20),
            (nameof(khaoz_tiles_clearance_issue_counts.failure), 24));
        CheckLayout<khaoz_tiles_cell_request>(24, 4,
            (nameof(khaoz_tiles_cell_request.byte_size), 0),
            (nameof(khaoz_tiles_cell_request.abi_version), 4),
            (nameof(khaoz_tiles_cell_request.tile), 8),
            (nameof(khaoz_tiles_cell_request.include_no_draw), 20),
            (nameof(khaoz_tiles_cell_request.reserved), 21));
        CheckLayout<khaoz_tiles_cell_desc>(16, 4,
            (nameof(khaoz_tiles_cell_desc.underlay), 0),
            (nameof(khaoz_tiles_cell_desc.overlay), 2),
            (nameof(khaoz_tiles_cell_desc.settings), 4),
            (nameof(khaoz_tiles_cell_desc.authored_shape), 5),
            (nameof(khaoz_tiles_cell_desc.raw_rotation), 6),
            (nameof(khaoz_tiles_cell_desc.effective_cut), 7),
            (nameof(khaoz_tiles_cell_desc.split_sw_ne), 8),
            (nameof(khaoz_tiles_cell_desc.drawable), 9),
            (nameof(khaoz_tiles_cell_desc.reserved), 10),
            (nameof(khaoz_tiles_cell_desc.triangle_count), 12));
        CheckLayout<khaoz_tiles_lattice_triangle>(4, 1,
            (nameof(khaoz_tiles_lattice_triangle.a), 0),
            (nameof(khaoz_tiles_lattice_triangle.b), 1),
            (nameof(khaoz_tiles_lattice_triangle.c), 2),
            (nameof(khaoz_tiles_lattice_triangle.overlay), 3));
        CheckLayout<khaoz_tiles_triangle_buffers>(16, 8,
            (nameof(khaoz_tiles_triangle_buffers.triangles), 0),
            (nameof(khaoz_tiles_triangle_buffers.triangle_capacity), 8),
            (nameof(khaoz_tiles_triangle_buffers.reserved), 12));
        CheckLayout<khaoz_tiles_triangle_counts>(8, 4,
            (nameof(khaoz_tiles_triangle_counts.triangles_written), 0),
            (nameof(khaoz_tiles_triangle_counts.triangles_required), 4));
        CheckLayout<khaoz_tiles_mesh_buffers>(24, 8,
            (nameof(khaoz_tiles_mesh_buffers.positions), 0),
            (nameof(khaoz_tiles_mesh_buffers.indices), 8),
            (nameof(khaoz_tiles_mesh_buffers.position_capacity), 16),
            (nameof(khaoz_tiles_mesh_buffers.index_capacity), 20));
        CheckLayout<khaoz_tiles_mesh_counts>(16, 4,
            (nameof(khaoz_tiles_mesh_counts.positions_written), 0),
            (nameof(khaoz_tiles_mesh_counts.positions_required), 4),
            (nameof(khaoz_tiles_mesh_counts.indices_written), 8),
            (nameof(khaoz_tiles_mesh_counts.indices_required), 12));
        CheckLayout<khaoz_tiles_lattice_request>(32, 4,
            (nameof(khaoz_tiles_lattice_request.byte_size), 0),
            (nameof(khaoz_tiles_lattice_request.abi_version), 4),
            (nameof(khaoz_tiles_lattice_request.tile), 8),
            (nameof(khaoz_tiles_lattice_request.origin_x), 20),
            (nameof(khaoz_tiles_lattice_request.origin_z), 24),
            (nameof(khaoz_tiles_lattice_request.point), 28),
            (nameof(khaoz_tiles_lattice_request.reserved), 29));
        CheckVocabulary<khaoz_tiles_lattice_point>(8, "271d9ef528803be2904d86deef39f3b16f357343526b17c0695a05f30a56a82f");
        CheckVocabulary<khaoz_tiles_direction>(8, "a265edb0208730a2c9efc9d449ec5f86c24a86af9769eafebfcd2786e4338b1f");
        CheckVocabulary<khaoz_tiles_corner_mode>(2, "90ffbb07062d6220902f3e3a2d73e146878bcb1f3ad705bea8c30c1d185f50a0");
        CheckVocabulary<khaoz_tiles_corner_availability>(3, "ff2296964a9ccd9b8446d782e0d196e09e91403b4ea7b78ae807ba807b24926f");
        CheckLayout<khaoz_tiles_refusal>(48, 8,
            (nameof(khaoz_tiles_refusal.present), 0), (nameof(khaoz_tiles_refusal.family), 1),
            (nameof(khaoz_tiles_refusal.has_reason), 2), (nameof(khaoz_tiles_refusal.reserved), 3),
            (nameof(khaoz_tiles_refusal.reason), 4), (nameof(khaoz_tiles_refusal.scalar_presence), 8),
            (nameof(khaoz_tiles_refusal.rx), 16), (nameof(khaoz_tiles_refusal.rz), 20),
            (nameof(khaoz_tiles_refusal.plane), 24), (nameof(khaoz_tiles_refusal.reserved2), 28),
            (nameof(khaoz_tiles_refusal.object_id), 32), (nameof(khaoz_tiles_refusal.detail), 40));
    }

    [Fact]
    public void RefusalNumbersStayFrozen()
    {
        CheckVocabulary<khaoz_tiles_refusal_family>(6, "d90af26548191b87edb305b410b611e52b2e03b829b1b92198cfed714a0123bb");
        CheckVocabulary<khaoz_tiles_write_reason>(6, "3ca04d7c0bd097043e63d11d9316ff732949f20eb1ed3954c8ec72aec9c4fde7");
        CheckVocabulary<khaoz_tiles_scalar_presence>(3, "45a5d44c004723c0e3394e000917418c31a4fc3e0a06d7e0c026d9bc4ca38f2e");
        CheckVocabulary<khaoz_tiles_refusal_reason>(150, "133eac40b814833b6abb4679658a81e6500039ae5382f4569634246ae27adac5");
        CheckVocabulary<khaoz_tiles_wire_type>(11, "8cf772ec9985be1fdc2da02ec969a857ba8c0fd1f8fc6499ed232ad2bd33f061");
        CheckVocabulary<khaoz_tiles_refusal_field>(101, "afbf8f2a69d17742c249bcb7438b1335a8420b4d068feb76b0df5cc94ebeb7b6");

        Assert.Equal(
            Enum.GetValues<khaoz_tiles_refusal_reason>().Select(value => (value.ToString(), (int)value)),
            Enum.GetValues<TileWorldRefusal>().Select(value => (
                "KHAOZ_TILES_REASON_" + Regex.Replace(value.ToString(), "(?<=[a-z0-9])(?=[A-Z])", "_").ToUpperInvariant(),
                (int)value)));
    }

    [Fact]
    public void ReasonZeroAndZeroIdentifiersArePresentOnlyWithTheirFlags()
    {
        TileNativeRefusal.ThrowIfFailed((int)KHAOZ_OK, default);
        var refusal = new khaoz_tiles_refusal
        {
            present = 1,
            family = (byte)khaoz_tiles_refusal_family.KHAOZ_TILES_FAMILY_WORLD,
            reason = 0,
            scalar_presence = (ulong)(KHAOZ_TILES_HAS_REGION | KHAOZ_TILES_HAS_PLANE | KHAOZ_TILES_HAS_OBJECT_ID),
        };
        Assert.Throws<InvalidOperationException>(() => TileNativeRefusal.ThrowIfFailed((int)KHAOZ_OK, refusal));
        refusal.has_reason = 1;
        var present = Assert.Throws<TileWorldException>(() => TileNativeRefusal.ThrowIfFailed((int)KHAOZ_OK, refusal));
        Assert.Equal(TileWorldRefusal.RegionMissing, present.Reason);
        Assert.Equal(new RegionCoord(0, 0), present.Region);
        Assert.Equal(0, present.Plane);
        Assert.Equal(0L, present.ObjectId);

        refusal.scalar_presence = 0;
        var absent = Assert.Throws<TileWorldException>(() => TileNativeRefusal.ThrowIfFailed((int)KHAOZ_OK, refusal));
        Assert.Equal(TileWorldRefusal.RegionMissing, absent.Reason);
        Assert.Null(absent.Region);
        Assert.Null(absent.Plane);
        Assert.Null(absent.ObjectId);
    }

    [NativeFact]
    public void DisposedLeaseStaysLiveUntilBorrowEnds()
    {
        var description = new khaoz_worldstore_document_desc
        {
            byte_size = (uint)sizeof(khaoz_worldstore_document_desc),
            abi_version = KHAOZ_NATIVE_ABI_VERSION,
        };
        ulong documentToken;
        Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_create_document(&description, &documentToken));
        using var document = TileStoreHandle.AdoptDocument(documentToken);
        khaoz_worldstore_lease_info info;
        Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_lease_current(documentToken, &info));
        using var lease = TileStoreHandle.AdoptLease(info.lease);
        document.Dispose();

        var counts = lease.Borrow(token =>
        {
            lease.Dispose();
            khaoz_worldstore_change_counts borrowedCounts;
            Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_read_changes(token, token, null, 0, &borrowedCounts));
            return borrowedCounts;
        });

        Assert.Equal(0u, counts.written);
        Assert.Equal(0u, counts.required);
        Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE,
            khaoz_worldstore_read_changes(info.lease, info.lease, null, 0, &counts));
    }

    private static void CheckLayout<T>(int size, int alignment, params (string Field, int Offset)[] fields)
        where T : unmanaged
    {
        Assert.Equal(size, sizeof(T));
        AlignmentProbe<T> probe = default;
        Assert.Equal(alignment, Unsafe.ByteOffset(ref probe.Prefix, ref Unsafe.As<T, byte>(ref probe.Value)));
        Assert.NotEmpty(fields);
        foreach (var (field, offset) in fields)
            Assert.Equal(offset, Marshal.OffsetOf<T>(field));
    }

    private static void CheckVocabulary<T>(int count, string hash) where T : struct, Enum
    {
        var values = Enum.GetValues<T>();
        Assert.Equal(count, values.Length);
        string lines = string.Concat(values.Select(value =>
            string.Create(CultureInfo.InvariantCulture, $"{value}={Convert.ToInt32(value, CultureInfo.InvariantCulture)}\n")));
        Assert.Equal(hash, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(lines))));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AlignmentProbe<T> where T : unmanaged
    {
        public byte Prefix;
        public T Value;
    }
}
