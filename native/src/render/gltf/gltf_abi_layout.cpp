#include "accessor_scans.hpp"
#include "animations.hpp"
#include "coverage_source.hpp"
#include "geometry.hpp"
#include "geometry_streams.hpp"
#include "geometry_vertex.hpp"
#include "khaoz/khaoz_gltf.h"
#include "limits.hpp"
#include "skinned_geometry.hpp"
#include "tables.hpp"
#include "weld_mesh.hpp"
#include "world_matrices.hpp"

#include <cstddef>

namespace khaoz::render::gltf {

static_assert(KHAOZ_GLTF_MAX_FILE_BYTES == limits::file_bytes.most);
static_assert(KHAOZ_GLTF_MAX_EXTERNAL_BYTES == limits::external_bytes.most);
static_assert(static_cast<uint32_t>(refusal_reason::file_too_large) + 1 == KHAOZ_GLTF_REASON_FILE_TOO_LARGE);
static_assert(static_cast<uint32_t>(refusal_reason::json_too_large) + 1 == KHAOZ_GLTF_REASON_JSON_TOO_LARGE);
static_assert(static_cast<uint32_t>(refusal_reason::buffers_too_large) + 1 == KHAOZ_GLTF_REASON_BUFFERS_TOO_LARGE);
static_assert(static_cast<uint32_t>(refusal_reason::json_too_deep) + 1 == KHAOZ_GLTF_REASON_JSON_TOO_DEEP);
static_assert(static_cast<uint32_t>(refusal_reason::table_too_long) + 1 == KHAOZ_GLTF_REASON_TABLE_TOO_LONG);
static_assert(static_cast<uint32_t>(refusal_reason::too_many_primitives) + 1 == KHAOZ_GLTF_REASON_TOO_MANY_PRIMITIVES);
static_assert(static_cast<uint32_t>(refusal_reason::too_many_attributes) + 1 == KHAOZ_GLTF_REASON_TOO_MANY_ATTRIBUTES);
static_assert(static_cast<uint32_t>(refusal_reason::node_too_deep) + 1 == KHAOZ_GLTF_REASON_NODE_TOO_DEEP);
static_assert(static_cast<uint32_t>(refusal_reason::accessor_too_long) + 1 == KHAOZ_GLTF_REASON_ACCESSOR_TOO_LONG);
static_assert(static_cast<uint32_t>(refusal_reason::decoded_bytes_over_budget) + 1 ==
              KHAOZ_GLTF_REASON_DECODED_BYTES_OVER_BUDGET);
static_assert(static_cast<uint32_t>(refusal_reason::visits_over_budget) + 1 == KHAOZ_GLTF_REASON_VISITS_OVER_BUDGET);
static_assert(static_cast<uint32_t>(refusal_reason::sparse_over_accessor) + 1 ==
              KHAOZ_GLTF_REASON_SPARSE_OVER_ACCESSOR);
static_assert(static_cast<uint32_t>(refusal_reason::string_too_long) + 1 == KHAOZ_GLTF_REASON_STRING_TOO_LONG);
static_assert(static_cast<uint32_t>(refusal_reason::arithmetic_overflow) + 1 == KHAOZ_GLTF_REASON_ARITHMETIC_OVERFLOW);
static_assert(static_cast<uint32_t>(refusal_reason::number_over_32_bits) + 1 == KHAOZ_GLTF_REASON_NUMBER_OVER_32_BITS);
static_assert(static_cast<uint32_t>(refusal_reason::range_outside_bytes) + 1 == KHAOZ_GLTF_REASON_RANGE_OUTSIDE_BYTES);
static_assert(static_cast<uint32_t>(refusal_reason::glb_header_truncated) + 1 ==
              KHAOZ_GLTF_REASON_GLB_HEADER_TRUNCATED);
static_assert(static_cast<uint32_t>(refusal_reason::glb_bad_magic) + 1 == KHAOZ_GLTF_REASON_GLB_BAD_MAGIC);
static_assert(static_cast<uint32_t>(refusal_reason::glb_bad_version) + 1 == KHAOZ_GLTF_REASON_GLB_BAD_VERSION);
static_assert(static_cast<uint32_t>(refusal_reason::glb_length_past_file) + 1 ==
              KHAOZ_GLTF_REASON_GLB_LENGTH_PAST_FILE);
static_assert(static_cast<uint32_t>(refusal_reason::glb_bytes_after_length) + 1 ==
              KHAOZ_GLTF_REASON_GLB_BYTES_AFTER_LENGTH);
static_assert(static_cast<uint32_t>(refusal_reason::glb_chunk_head_truncated) + 1 ==
              KHAOZ_GLTF_REASON_GLB_CHUNK_HEAD_TRUNCATED);
static_assert(static_cast<uint32_t>(refusal_reason::glb_chunk_empty) + 1 == KHAOZ_GLTF_REASON_GLB_CHUNK_EMPTY);
static_assert(static_cast<uint32_t>(refusal_reason::glb_chunk_unpadded) + 1 == KHAOZ_GLTF_REASON_GLB_CHUNK_UNPADDED);
static_assert(static_cast<uint32_t>(refusal_reason::glb_chunk_past_length) + 1 ==
              KHAOZ_GLTF_REASON_GLB_CHUNK_PAST_LENGTH);
static_assert(static_cast<uint32_t>(refusal_reason::glb_json_not_first) + 1 == KHAOZ_GLTF_REASON_GLB_JSON_NOT_FIRST);
static_assert(static_cast<uint32_t>(refusal_reason::glb_chunk_repeated) + 1 == KHAOZ_GLTF_REASON_GLB_CHUNK_REPEATED);
static_assert(static_cast<uint32_t>(refusal_reason::glb_binary_not_second) + 1 ==
              KHAOZ_GLTF_REASON_GLB_BINARY_NOT_SECOND);
static_assert(static_cast<uint32_t>(refusal_reason::index_out_of_range) + 1 == KHAOZ_GLTF_REASON_INDEX_OUT_OF_RANGE);
static_assert(static_cast<uint32_t>(refusal_reason::view_empty) + 1 == KHAOZ_GLTF_REASON_VIEW_EMPTY);
static_assert(static_cast<uint32_t>(refusal_reason::view_past_buffer) + 1 == KHAOZ_GLTF_REASON_VIEW_PAST_BUFFER);
static_assert(static_cast<uint32_t>(refusal_reason::view_stride_invalid) + 1 == KHAOZ_GLTF_REASON_VIEW_STRIDE_INVALID);
static_assert(static_cast<uint32_t>(refusal_reason::view_stride_over_length) + 1 ==
              KHAOZ_GLTF_REASON_VIEW_STRIDE_OVER_LENGTH);
static_assert(static_cast<uint32_t>(refusal_reason::accessor_empty) + 1 == KHAOZ_GLTF_REASON_ACCESSOR_EMPTY);
static_assert(static_cast<uint32_t>(refusal_reason::accessor_normalized_type) + 1 ==
              KHAOZ_GLTF_REASON_ACCESSOR_NORMALIZED_TYPE);
static_assert(static_cast<uint32_t>(refusal_reason::accessor_offset_without_view) + 1 ==
              KHAOZ_GLTF_REASON_ACCESSOR_OFFSET_WITHOUT_VIEW);
static_assert(static_cast<uint32_t>(refusal_reason::accessor_bounds_size) + 1 ==
              KHAOZ_GLTF_REASON_ACCESSOR_BOUNDS_SIZE);
static_assert(static_cast<uint32_t>(refusal_reason::accessor_stride_below_element) + 1 ==
              KHAOZ_GLTF_REASON_ACCESSOR_STRIDE_BELOW_ELEMENT);
static_assert(static_cast<uint32_t>(refusal_reason::index_view_format) + 1 == KHAOZ_GLTF_REASON_INDEX_VIEW_FORMAT);
static_assert(static_cast<uint32_t>(refusal_reason::vertex_element_unaligned) + 1 ==
              KHAOZ_GLTF_REASON_VERTEX_ELEMENT_UNALIGNED);
static_assert(static_cast<uint32_t>(refusal_reason::accessor_unaligned) + 1 == KHAOZ_GLTF_REASON_ACCESSOR_UNALIGNED);
static_assert(static_cast<uint32_t>(refusal_reason::accessor_past_view) + 1 == KHAOZ_GLTF_REASON_ACCESSOR_PAST_VIEW);
static_assert(static_cast<uint32_t>(refusal_reason::accessor_value_outside_bounds) + 1 ==
              KHAOZ_GLTF_REASON_ACCESSOR_VALUE_OUTSIDE_BOUNDS);
static_assert(static_cast<uint32_t>(refusal_reason::sparse_empty) + 1 == KHAOZ_GLTF_REASON_SPARSE_EMPTY);
static_assert(static_cast<uint32_t>(refusal_reason::sparse_index_type) + 1 == KHAOZ_GLTF_REASON_SPARSE_INDEX_TYPE);
static_assert(static_cast<uint32_t>(refusal_reason::sparse_view_strided) + 1 == KHAOZ_GLTF_REASON_SPARSE_VIEW_STRIDED);
static_assert(static_cast<uint32_t>(refusal_reason::sparse_index_out_of_range) + 1 ==
              KHAOZ_GLTF_REASON_SPARSE_INDEX_OUT_OF_RANGE);
static_assert(static_cast<uint32_t>(refusal_reason::primitive_mode_unknown) + 1 ==
              KHAOZ_GLTF_REASON_PRIMITIVE_MODE_UNKNOWN);
static_assert(static_cast<uint32_t>(refusal_reason::attribute_count_mismatch) + 1 ==
              KHAOZ_GLTF_REASON_ATTRIBUTE_COUNT_MISMATCH);
static_assert(static_cast<uint32_t>(refusal_reason::attribute_format) + 1 == KHAOZ_GLTF_REASON_ATTRIBUTE_FORMAT);
static_assert(static_cast<uint32_t>(refusal_reason::attribute_overlap) + 1 == KHAOZ_GLTF_REASON_ATTRIBUTE_OVERLAP);
static_assert(static_cast<uint32_t>(refusal_reason::position_not_finite) + 1 == KHAOZ_GLTF_REASON_POSITION_NOT_FINITE);
static_assert(static_cast<uint32_t>(refusal_reason::normal_not_unit) + 1 == KHAOZ_GLTF_REASON_NORMAL_NOT_UNIT);
static_assert(static_cast<uint32_t>(refusal_reason::tangent_sign) + 1 == KHAOZ_GLTF_REASON_TANGENT_SIGN);
static_assert(static_cast<uint32_t>(refusal_reason::tangent_not_unit) + 1 == KHAOZ_GLTF_REASON_TANGENT_NOT_UNIT);
static_assert(static_cast<uint32_t>(refusal_reason::joint_invalid) + 1 == KHAOZ_GLTF_REASON_JOINT_INVALID);
static_assert(static_cast<uint32_t>(refusal_reason::joint_out_of_range) + 1 == KHAOZ_GLTF_REASON_JOINT_OUT_OF_RANGE);
static_assert(static_cast<uint32_t>(refusal_reason::weight_set_missing) + 1 == KHAOZ_GLTF_REASON_WEIGHT_SET_MISSING);
static_assert(static_cast<uint32_t>(refusal_reason::weight_sets_differ) + 1 == KHAOZ_GLTF_REASON_WEIGHT_SETS_DIFFER);
static_assert(static_cast<uint32_t>(refusal_reason::weight_sum) + 1 == KHAOZ_GLTF_REASON_WEIGHT_SUM);
static_assert(static_cast<uint32_t>(refusal_reason::index_format) + 1 == KHAOZ_GLTF_REASON_INDEX_FORMAT);
static_assert(static_cast<uint32_t>(refusal_reason::index_sparse) + 1 == KHAOZ_GLTF_REASON_INDEX_SPARSE);
static_assert(static_cast<uint32_t>(refusal_reason::index_view_target) + 1 == KHAOZ_GLTF_REASON_INDEX_VIEW_TARGET);
static_assert(static_cast<uint32_t>(refusal_reason::index_view_strided) + 1 == KHAOZ_GLTF_REASON_INDEX_VIEW_STRIDED);
static_assert(static_cast<uint32_t>(refusal_reason::index_count_for_mode) + 1 ==
              KHAOZ_GLTF_REASON_INDEX_COUNT_FOR_MODE);
static_assert(static_cast<uint32_t>(refusal_reason::index_past_vertices) + 1 == KHAOZ_GLTF_REASON_INDEX_PAST_VERTICES);
static_assert(static_cast<uint32_t>(refusal_reason::index_past_vertices_undrawn) + 1 ==
              KHAOZ_GLTF_REASON_INDEX_PAST_VERTICES_UNDRAWN);
static_assert(static_cast<uint32_t>(refusal_reason::index_restart_value) + 1 == KHAOZ_GLTF_REASON_INDEX_RESTART_VALUE);
static_assert(static_cast<uint32_t>(refusal_reason::node_two_parents) + 1 == KHAOZ_GLTF_REASON_NODE_TWO_PARENTS);
static_assert(static_cast<uint32_t>(refusal_reason::node_cycle) + 1 == KHAOZ_GLTF_REASON_NODE_CYCLE);
static_assert(static_cast<uint32_t>(refusal_reason::scene_root_has_parent) + 1 ==
              KHAOZ_GLTF_REASON_SCENE_ROOT_HAS_PARENT);
static_assert(static_cast<uint32_t>(refusal_reason::node_matrix_with_parts) + 1 ==
              KHAOZ_GLTF_REASON_NODE_MATRIX_WITH_PARTS);
static_assert(static_cast<uint32_t>(refusal_reason::node_matrix_not_affine) + 1 ==
              KHAOZ_GLTF_REASON_NODE_MATRIX_NOT_AFFINE);
static_assert(static_cast<uint32_t>(refusal_reason::node_matrix_not_invertible) + 1 ==
              KHAOZ_GLTF_REASON_NODE_MATRIX_NOT_INVERTIBLE);
static_assert(static_cast<uint32_t>(refusal_reason::node_matrix_not_decomposable) + 1 ==
              KHAOZ_GLTF_REASON_NODE_MATRIX_NOT_DECOMPOSABLE);
static_assert(static_cast<uint32_t>(refusal_reason::node_translation_not_finite) + 1 ==
              KHAOZ_GLTF_REASON_NODE_TRANSLATION_NOT_FINITE);
static_assert(static_cast<uint32_t>(refusal_reason::node_rotation_not_unit) + 1 ==
              KHAOZ_GLTF_REASON_NODE_ROTATION_NOT_UNIT);
static_assert(static_cast<uint32_t>(refusal_reason::node_scale_not_finite) + 1 ==
              KHAOZ_GLTF_REASON_NODE_SCALE_NOT_FINITE);
static_assert(static_cast<uint32_t>(refusal_reason::morph_weights_without_mesh) + 1 ==
              KHAOZ_GLTF_REASON_MORPH_WEIGHTS_WITHOUT_MESH);
static_assert(static_cast<uint32_t>(refusal_reason::skin_without_mesh) + 1 == KHAOZ_GLTF_REASON_SKIN_WITHOUT_MESH);
static_assert(static_cast<uint32_t>(refusal_reason::skinned_mesh_without_joints) + 1 ==
              KHAOZ_GLTF_REASON_SKINNED_MESH_WITHOUT_JOINTS);
static_assert(static_cast<uint32_t>(refusal_reason::skin_without_joints) + 1 == KHAOZ_GLTF_REASON_SKIN_WITHOUT_JOINTS);
static_assert(static_cast<uint32_t>(refusal_reason::skin_joints_in_two_trees) + 1 ==
              KHAOZ_GLTF_REASON_SKIN_JOINTS_IN_TWO_TREES);
static_assert(static_cast<uint32_t>(refusal_reason::inverse_binds_count) + 1 == KHAOZ_GLTF_REASON_INVERSE_BINDS_COUNT);
static_assert(static_cast<uint32_t>(refusal_reason::inverse_binds_format) + 1 ==
              KHAOZ_GLTF_REASON_INVERSE_BINDS_FORMAT);
static_assert(static_cast<uint32_t>(refusal_reason::inverse_binds_view_target) + 1 ==
              KHAOZ_GLTF_REASON_INVERSE_BINDS_VIEW_TARGET);
static_assert(static_cast<uint32_t>(refusal_reason::inverse_bind_matrix) + 1 == KHAOZ_GLTF_REASON_INVERSE_BIND_MATRIX);
static_assert(static_cast<uint32_t>(refusal_reason::animation_input_format) + 1 ==
              KHAOZ_GLTF_REASON_ANIMATION_INPUT_FORMAT);
static_assert(static_cast<uint32_t>(refusal_reason::animation_output_format) + 1 ==
              KHAOZ_GLTF_REASON_ANIMATION_OUTPUT_FORMAT);
static_assert(static_cast<uint32_t>(refusal_reason::animation_output_count) + 1 ==
              KHAOZ_GLTF_REASON_ANIMATION_OUTPUT_COUNT);
static_assert(static_cast<uint32_t>(refusal_reason::animation_view) + 1 == KHAOZ_GLTF_REASON_ANIMATION_VIEW);
static_assert(static_cast<uint32_t>(refusal_reason::json_invalid) + 1 == KHAOZ_GLTF_REASON_JSON_INVALID);
static_assert(static_cast<uint32_t>(refusal_reason::json_invalid_text) + 1 == KHAOZ_GLTF_REASON_JSON_INVALID_TEXT);
static_assert(static_cast<uint32_t>(refusal_reason::json_duplicate_member) + 1 ==
              KHAOZ_GLTF_REASON_JSON_DUPLICATE_MEMBER);
static_assert(static_cast<uint32_t>(refusal_reason::json_wrong_type) + 1 == KHAOZ_GLTF_REASON_JSON_WRONG_TYPE);
static_assert(static_cast<uint32_t>(refusal_reason::json_not_an_integer) + 1 == KHAOZ_GLTF_REASON_JSON_NOT_AN_INTEGER);
static_assert(static_cast<uint32_t>(refusal_reason::json_number_not_finite) + 1 ==
              KHAOZ_GLTF_REASON_JSON_NUMBER_NOT_FINITE);
static_assert(static_cast<uint32_t>(refusal_reason::json_array_length) + 1 == KHAOZ_GLTF_REASON_JSON_ARRAY_LENGTH);
static_assert(static_cast<uint32_t>(refusal_reason::json_unknown_value) + 1 == KHAOZ_GLTF_REASON_JSON_UNKNOWN_VALUE);
static_assert(static_cast<uint32_t>(refusal_reason::asset_version_unsupported) + 1 ==
              KHAOZ_GLTF_REASON_ASSET_VERSION_UNSUPPORTED);
static_assert(static_cast<uint32_t>(refusal_reason::required_extension_unknown) + 1 ==
              KHAOZ_GLTF_REASON_REQUIRED_EXTENSION_UNKNOWN);
static_assert(static_cast<uint32_t>(refusal_reason::extension_not_listed) + 1 ==
              KHAOZ_GLTF_REASON_EXTENSION_NOT_LISTED);
static_assert(static_cast<uint32_t>(refusal_reason::mesh_morph_targets_differ) + 1 ==
              KHAOZ_GLTF_REASON_MESH_MORPH_TARGETS_DIFFER);
static_assert(static_cast<uint32_t>(refusal_reason::mesh_morph_weights_count) + 1 ==
              KHAOZ_GLTF_REASON_MESH_MORPH_WEIGHTS_COUNT);
static_assert(static_cast<uint32_t>(refusal_reason::buffer_without_data) + 1 == KHAOZ_GLTF_REASON_BUFFER_WITHOUT_DATA);
static_assert(static_cast<uint32_t>(refusal_reason::buffer_empty) + 1 == KHAOZ_GLTF_REASON_BUFFER_EMPTY);
static_assert(static_cast<uint32_t>(refusal_reason::buffer_too_short) + 1 == KHAOZ_GLTF_REASON_BUFFER_TOO_SHORT);
static_assert(static_cast<uint32_t>(refusal_reason::data_uri_unsupported) + 1 ==
              KHAOZ_GLTF_REASON_DATA_URI_UNSUPPORTED);
static_assert(static_cast<uint32_t>(refusal_reason::data_uri_invalid_base64) + 1 ==
              KHAOZ_GLTF_REASON_DATA_URI_INVALID_BASE64);
static_assert(static_cast<uint32_t>(refusal_reason::external_without_files) + 1 ==
              KHAOZ_GLTF_REASON_EXTERNAL_WITHOUT_FILES);
static_assert(static_cast<uint32_t>(refusal_reason::external_path_rooted) + 1 ==
              KHAOZ_GLTF_REASON_EXTERNAL_PATH_ROOTED);
static_assert(static_cast<uint32_t>(refusal_reason::external_path_character) + 1 ==
              KHAOZ_GLTF_REASON_EXTERNAL_PATH_CHARACTER);
static_assert(static_cast<uint32_t>(refusal_reason::external_path_names_no_file) + 1 ==
              KHAOZ_GLTF_REASON_EXTERNAL_PATH_NAMES_NO_FILE);
static_assert(static_cast<uint32_t>(refusal_reason::external_files_too_large) + 1 ==
              KHAOZ_GLTF_REASON_EXTERNAL_FILES_TOO_LARGE);
static_assert(static_cast<uint32_t>(refusal_reason::external_path_device_name) + 1 ==
              KHAOZ_GLTF_REASON_EXTERNAL_PATH_DEVICE_NAME);
static_assert(static_cast<uint32_t>(refusal_reason::external_path_part_ending) + 1 ==
              KHAOZ_GLTF_REASON_EXTERNAL_PATH_PART_ENDING);
static_assert(static_cast<uint32_t>(refusal_reason::material_value_out_of_range) + 1 ==
              KHAOZ_GLTF_REASON_MATERIAL_VALUE_OUT_OF_RANGE);
static_assert(static_cast<uint32_t>(refusal_reason::image_view_target) + 1 == KHAOZ_GLTF_REASON_IMAGE_VIEW_TARGET);
static_assert(static_cast<uint32_t>(refusal_reason::primitive_attributes_empty) + 1 ==
              KHAOZ_GLTF_REASON_PRIMITIVE_ATTRIBUTES_EMPTY);
static_assert(static_cast<uint32_t>(refusal_reason::morph_target_empty) + 1 == KHAOZ_GLTF_REASON_MORPH_TARGET_EMPTY);
static_assert(static_cast<uint32_t>(refusal_reason::corners_over_budget) + 1 == KHAOZ_GLTF_REASON_CORNERS_OVER_BUDGET);
static_assert(static_cast<uint32_t>(refusal_reason::invalid_world_transform) + 1 ==
              KHAOZ_GLTF_REASON_INVALID_WORLD_TRANSFORM);
static_assert(static_cast<uint32_t>(refusal_reason::no_triangles) + 1 == KHAOZ_GLTF_REASON_NO_TRIANGLES);
static_assert(static_cast<uint32_t>(refusal_reason::weld_probes_over_budget) + 1 ==
              KHAOZ_GLTF_REASON_WELD_PROBES_OVER_BUDGET);
static_assert(static_cast<uint32_t>(refusal_reason::vertices_over_budget) + 1 ==
              KHAOZ_GLTF_REASON_VERTICES_OVER_BUDGET);
static_assert(static_cast<uint32_t>(refusal_reason::keys_over_budget) + 1 == KHAOZ_GLTF_REASON_KEYS_OVER_BUDGET);
static_assert(static_cast<uint32_t>(refusal_reason::no_skinned_mesh) + 1 == KHAOZ_GLTF_REASON_NO_SKINNED_MESH);
static_assert(static_cast<uint32_t>(refusal_reason::skin_joint_limit) + 1 == KHAOZ_GLTF_REASON_SKIN_JOINT_LIMIT);
static_assert(static_cast<uint32_t>(refusal_reason::skin_joint_index) + 1 == KHAOZ_GLTF_REASON_SKIN_JOINT_INDEX);
static_assert(static_cast<uint32_t>(refusal_reason::animation_sparse_rotation) + 1 ==
              KHAOZ_GLTF_REASON_ANIMATION_SPARSE_ROTATION);
static_assert(static_cast<uint32_t>(refusal_reason::incompatible_skin) + 1 == KHAOZ_GLTF_REASON_INCOMPATIBLE_SKIN);
static_assert(static_cast<uint32_t>(refusal_reason::accessor_value_not_finite) + 1 ==
              KHAOZ_GLTF_REASON_ACCESSOR_VALUE_NOT_FINITE);
static_assert(static_cast<uint32_t>(gltf_table::file) == KHAOZ_GLTF_TABLE_FILE);
static_assert(static_cast<uint32_t>(gltf_table::json) == KHAOZ_GLTF_TABLE_JSON);
static_assert(static_cast<uint32_t>(gltf_table::buffers) == KHAOZ_GLTF_TABLE_BUFFERS);
static_assert(static_cast<uint32_t>(gltf_table::buffer_views) == KHAOZ_GLTF_TABLE_BUFFER_VIEWS);
static_assert(static_cast<uint32_t>(gltf_table::accessors) == KHAOZ_GLTF_TABLE_ACCESSORS);
static_assert(static_cast<uint32_t>(gltf_table::images) == KHAOZ_GLTF_TABLE_IMAGES);
static_assert(static_cast<uint32_t>(gltf_table::textures) == KHAOZ_GLTF_TABLE_TEXTURES);
static_assert(static_cast<uint32_t>(gltf_table::samplers) == KHAOZ_GLTF_TABLE_SAMPLERS);
static_assert(static_cast<uint32_t>(gltf_table::materials) == KHAOZ_GLTF_TABLE_MATERIALS);
static_assert(static_cast<uint32_t>(gltf_table::meshes) == KHAOZ_GLTF_TABLE_MESHES);
static_assert(static_cast<uint32_t>(gltf_table::primitives) == KHAOZ_GLTF_TABLE_PRIMITIVES);
static_assert(static_cast<uint32_t>(gltf_table::nodes) == KHAOZ_GLTF_TABLE_NODES);
static_assert(static_cast<uint32_t>(gltf_table::skins) == KHAOZ_GLTF_TABLE_SKINS);
static_assert(static_cast<uint32_t>(gltf_table::animations) == KHAOZ_GLTF_TABLE_ANIMATIONS);
static_assert(static_cast<uint32_t>(gltf_table::scenes) == KHAOZ_GLTF_TABLE_SCENES);
static_assert(static_cast<uint32_t>(gltf_table::cameras) == KHAOZ_GLTF_TABLE_CAMERAS);
static_assert(static_cast<uint32_t>(gltf_table::animation_samplers) == KHAOZ_GLTF_TABLE_ANIMATION_SAMPLERS);

static_assert(sizeof(khaoz_gltf_vertex) == sizeof(geometry_vertex));
static_assert(alignof(khaoz_gltf_vertex) == alignof(geometry_vertex));
static_assert(offsetof(khaoz_gltf_vertex, position) == offsetof(geometry_vertex, position));
static_assert(offsetof(khaoz_gltf_vertex, normal) == offsetof(geometry_vertex, normal));
static_assert(offsetof(khaoz_gltf_vertex, color) == offsetof(geometry_vertex, color));
static_assert(offsetof(khaoz_gltf_vertex, uv) == offsetof(geometry_vertex, uv));
static_assert(offsetof(khaoz_gltf_vertex, tangent) == offsetof(geometry_vertex, tangent));

static_assert(sizeof(khaoz_gltf_skinned_vertex) == sizeof(skinned_vertex));
static_assert(alignof(khaoz_gltf_skinned_vertex) == alignof(skinned_vertex));
static_assert(offsetof(khaoz_gltf_skinned_vertex, position) == offsetof(skinned_vertex, position));
static_assert(offsetof(khaoz_gltf_skinned_vertex, normal) == offsetof(skinned_vertex, normal));
static_assert(offsetof(khaoz_gltf_skinned_vertex, color) == offsetof(skinned_vertex, color));
static_assert(offsetof(khaoz_gltf_skinned_vertex, uv) == offsetof(skinned_vertex, uv));
static_assert(offsetof(khaoz_gltf_skinned_vertex, joints) == offsetof(skinned_vertex, joints));
static_assert(offsetof(khaoz_gltf_skinned_vertex, weights) == offsetof(skinned_vertex, weights));
static_assert(offsetof(khaoz_gltf_skinned_vertex, tangent) == offsetof(skinned_vertex, tangent));

static_assert(sizeof(khaoz_gltf_matrix) == sizeof(matrix_values));
static_assert(alignof(khaoz_gltf_matrix) == alignof(matrix_values));

static_assert(sizeof(khaoz_gltf_vec3) == sizeof(::khaoz::render::frame_vec3));
static_assert(alignof(khaoz_gltf_vec3) == alignof(::khaoz::render::frame_vec3));

static_assert(sizeof(khaoz_gltf_vec4) == sizeof(::khaoz::render::frame_vec4));
static_assert(alignof(khaoz_gltf_vec4) == alignof(::khaoz::render::frame_vec4));

static_assert(sizeof(khaoz_animation_pose) == sizeof(joint_pose));
static_assert(alignof(khaoz_animation_pose) == alignof(joint_pose));
static_assert(offsetof(khaoz_animation_pose, translation) == offsetof(joint_pose, translation));
static_assert(offsetof(khaoz_animation_pose, rotation) == offsetof(joint_pose, rotation));
static_assert(offsetof(khaoz_animation_pose, scale) == offsetof(joint_pose, scale));

static_assert(sizeof(khaoz_animation_track) == sizeof(clip_track));
static_assert(alignof(khaoz_animation_track) == alignof(clip_track));
static_assert(offsetof(khaoz_animation_track, node) == offsetof(clip_track, node));
static_assert(offsetof(khaoz_animation_track, channels) == offsetof(clip_track, channels));
static_assert(offsetof(khaoz_animation_track, translation) == offsetof(clip_track, translation));
static_assert(offsetof(khaoz_animation_track, rotation) == offsetof(clip_track, rotation));
static_assert(offsetof(khaoz_animation_track, scale) == offsetof(clip_track, scale));

static_assert(sizeof(khaoz_animation_channel) == sizeof(clip_channel));
static_assert(alignof(khaoz_animation_channel) == alignof(clip_channel));
static_assert(offsetof(khaoz_animation_channel, first_time) == offsetof(clip_channel, first_time));
static_assert(offsetof(khaoz_animation_channel, first_value) == offsetof(clip_channel, first_value));
static_assert(offsetof(khaoz_animation_channel, count) == offsetof(clip_channel, count));
static_assert(offsetof(khaoz_animation_channel, step) == offsetof(clip_channel, step));

static_assert(sizeof(khaoz_gltf_coverage_use) == sizeof(coverage_use));
static_assert(alignof(khaoz_gltf_coverage_use) == alignof(coverage_use));
static_assert(offsetof(khaoz_gltf_coverage_use, mesh) == offsetof(coverage_use, mesh));
static_assert(offsetof(khaoz_gltf_coverage_use, primitive) == offsetof(coverage_use, primitive));
static_assert(offsetof(khaoz_gltf_coverage_use, node) == offsetof(coverage_use, node));
static_assert(offsetof(khaoz_gltf_coverage_use, part) == offsetof(coverage_use, part));
static_assert(offsetof(khaoz_gltf_coverage_use, first_element) == offsetof(coverage_use, first_element));
static_assert(offsetof(khaoz_gltf_coverage_use, element_count) == offsetof(coverage_use, element_count));
static_assert(offsetof(khaoz_gltf_coverage_use, first_triangle) == offsetof(coverage_use, first_triangle));
static_assert(offsetof(khaoz_gltf_coverage_use, triangle_count) == offsetof(coverage_use, triangle_count));

static_assert(sizeof(khaoz_gltf_coverage_occurrence) == sizeof(coverage_occurrence));
static_assert(alignof(khaoz_gltf_coverage_occurrence) == alignof(coverage_occurrence));
static_assert(offsetof(khaoz_gltf_coverage_occurrence, mesh) == offsetof(coverage_occurrence, mesh));
static_assert(offsetof(khaoz_gltf_coverage_occurrence, node) == offsetof(coverage_occurrence, node));
static_assert(offsetof(khaoz_gltf_coverage_occurrence, world) == offsetof(coverage_occurrence, world));

static_assert(sizeof(khaoz_gltf_coverage_influence) == sizeof(coverage_influence));
static_assert(alignof(khaoz_gltf_coverage_influence) == alignof(coverage_influence));
static_assert(offsetof(khaoz_gltf_coverage_influence, joints) == offsetof(coverage_influence, joints));
static_assert(offsetof(khaoz_gltf_coverage_influence, weights) == offsetof(coverage_influence, weights));

static_assert(sizeof(khaoz_gltf_file) == 16);
static_assert(offsetof(khaoz_gltf_file, length) == 8);

static_assert(sizeof(khaoz_gltf_open_desc) == 32);
static_assert(offsetof(khaoz_gltf_open_desc, file) == 8);
static_assert(offsetof(khaoz_gltf_open_desc, flags) == 24);

static_assert(sizeof(khaoz_gltf_refusal) == 56);
static_assert(offsetof(khaoz_gltf_refusal, found) == 16);
static_assert(offsetof(khaoz_gltf_refusal, part) == 32);
static_assert(offsetof(khaoz_gltf_refusal, joints) == 40);

static_assert(sizeof(khaoz_gltf_build_desc) == 32);
static_assert(offsetof(khaoz_gltf_build_desc, base_color_count) == 20);
static_assert(offsetof(khaoz_gltf_build_desc, base_colors) == 24);

static_assert(sizeof(khaoz_gltf_request) == 28);
static_assert(offsetof(khaoz_gltf_request, uri) == 8);
static_assert(offsetof(khaoz_gltf_request, table) == 20);

static_assert(sizeof(khaoz_gltf_image) == 56);
static_assert(offsetof(khaoz_gltf_image, offset) == 16);
static_assert(offsetof(khaoz_gltf_image, owned) == 32);
static_assert(offsetof(khaoz_gltf_image, uri) == 40);
static_assert(offsetof(khaoz_gltf_image, uri_length) == 48);

static_assert(sizeof(khaoz_gltf_material) == 56);
static_assert(offsetof(khaoz_gltf_material, emissive_factor) == 20);
static_assert(offsetof(khaoz_gltf_material, base_color_factor) == 32);
static_assert(offsetof(khaoz_gltf_material, textured) == 52);

static_assert(sizeof(khaoz_gltf_part) == 24);
static_assert(offsetof(khaoz_gltf_part, indices) == 16);

static_assert(sizeof(khaoz_gltf_rig) == 28);
static_assert(offsetof(khaoz_gltf_rig, matrices) == 20);

static_assert(sizeof(khaoz_gltf_clip) == 44);
static_assert(offsetof(khaoz_gltf_clip, tracks) == 12);
static_assert(offsetof(khaoz_gltf_clip, quaternions) == 36);

static_assert(sizeof(khaoz_gltf_named_node) == 72);
static_assert(offsetof(khaoz_gltf_named_node, world) == 8);

static_assert(sizeof(khaoz_gltf_coverage) == 44);
static_assert(offsetof(khaoz_gltf_coverage, materials) == 36);

static_assert(sizeof(khaoz_gltf_counts) == 100);
static_assert(offsetof(khaoz_gltf_counts, text_bytes) == 96);

static_assert(sizeof(khaoz_gltf_buffers) == 312);
static_assert(offsetof(khaoz_gltf_buffers, capacity) == 8);
static_assert(offsetof(khaoz_gltf_buffers, vertices) == 112);
static_assert(offsetof(khaoz_gltf_buffers, text_bytes) == 304);

// GltfStrictMemory.cs in KhaozEngine.Render3D charges these sizes for the strict decode budget.
static_assert(sizeof(material_row) <= 144 && sizeof(image_row) <= 144 && sizeof(accessor_row) <= 144);
static_assert(sizeof(node_row) <= 224 && sizeof(primitive_row) <= 56 && sizeof(mesh_row) <= 80);
static_assert(sizeof(buffer_row) <= 48 && sizeof(buffer_view_row) <= 40);
static_assert(sizeof(texture_row) <= 40 && sizeof(texture_sampler_row) <= 24 && sizeof(scene_row) <= 24);
static_assert(sizeof(skin_row) <= 72 && sizeof(animation_row) <= 72);
static_assert(sizeof(accessor_facts) <= 80 && sizeof(accessor_stream) <= 24);
static_assert(sizeof(primitive_stream) <= 248 && sizeof(corner_transform) <= 136 && sizeof(node_world) <= 104);
static_assert(sizeof(rigid_mesh) <= 48 && sizeof(material_part) <= 56);

} // namespace khaoz::render::gltf
