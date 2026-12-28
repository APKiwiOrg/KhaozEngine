#pragma once

#include <array>
#include <cstdint>
#include <exception>
#include <optional>

namespace khaoz::render::gltf {

enum class refusal_reason : std::uint8_t {
    file_too_large,
    json_too_large,
    buffers_too_large,
    json_too_deep,
    table_too_long,
    too_many_primitives,
    too_many_attributes,
    node_too_deep,
    accessor_too_long,
    decoded_bytes_over_budget,
    visits_over_budget,
    sparse_over_accessor,
    string_too_long,
    arithmetic_overflow,
    number_over_32_bits,
    range_outside_bytes,
    glb_header_truncated,
    glb_bad_magic,
    glb_bad_version,
    glb_length_past_file,
    glb_bytes_after_length,
    glb_chunk_head_truncated,
    glb_chunk_empty,
    glb_chunk_unpadded,
    glb_chunk_past_length,
    glb_json_not_first,
    glb_chunk_repeated,
    glb_binary_not_second,
    index_out_of_range,
    view_empty,
    view_past_buffer,
    view_stride_invalid,
    view_stride_over_length,
    accessor_empty,
    accessor_normalized_type,
    accessor_offset_without_view,
    accessor_bounds_size,
    accessor_stride_below_element,
    index_view_format,
    vertex_element_unaligned,
    accessor_unaligned,
    accessor_past_view,
    accessor_value_outside_bounds,
    sparse_empty,
    sparse_index_type,
    sparse_view_strided,
    sparse_index_out_of_range,
    primitive_mode_unknown,
    attribute_count_mismatch,
    attribute_format,
    attribute_overlap,
    position_not_finite,
    normal_not_unit,
    tangent_sign,
    tangent_not_unit,
    joint_invalid,
    joint_out_of_range,
    weight_set_missing,
    weight_sets_differ,
    weight_sum,
    index_format,
    index_sparse,
    index_view_target,
    index_view_strided,
    index_count_for_mode,
    index_past_vertices,
    index_past_vertices_undrawn,
    index_restart_value,
    node_two_parents,
    node_cycle,
    scene_root_has_parent,
    node_matrix_with_parts,
    node_matrix_not_affine,
    node_matrix_not_invertible,
    node_matrix_not_decomposable,
    node_translation_not_finite,
    node_rotation_not_unit,
    node_scale_not_finite,
    morph_weights_without_mesh,
    skin_without_mesh,
    skinned_mesh_without_joints,
    skin_without_joints,
    skin_joints_in_two_trees,
    inverse_binds_count,
    inverse_binds_format,
    inverse_binds_view_target,
    inverse_bind_matrix,
    animation_input_format,
    animation_output_format,
    animation_output_count,
    animation_view,
    json_invalid,
    json_invalid_text,
    json_duplicate_member,
    json_wrong_type,
    json_not_an_integer,
    json_number_not_finite,
    json_array_length,
    json_unknown_value,
    asset_version_unsupported,
    required_extension_unknown,
    extension_not_listed,
    mesh_morph_targets_differ,
    mesh_morph_weights_count,
    buffer_without_data,
    buffer_empty,
    buffer_too_short,
    data_uri_unsupported,
    data_uri_invalid_base64,
    external_without_files,
    external_path_rooted,
    external_path_character,
    external_path_names_no_file,
    external_files_too_large,
    external_path_device_name,
    external_path_part_ending,
    material_value_out_of_range,
    image_view_target,
    primitive_attributes_empty,
    morph_target_empty,
    corners_over_budget,
    invalid_world_transform,
    no_triangles,
    weld_probes_over_budget,
    vertices_over_budget,
    keys_over_budget,
    no_skinned_mesh,
    skin_joint_limit,
    skin_joint_index,
    animation_sparse_rotation,
    incompatible_skin,
    accessor_value_not_finite
};

enum class gltf_table : std::uint8_t {
    file,
    json,
    buffers,
    buffer_views,
    accessors,
    images,
    textures,
    samplers,
    materials,
    meshes,
    primitives,
    nodes,
    skins,
    animations,
    scenes,
    cameras,
    animation_samplers // of all animations, counted through
};

// What found is for a material value out of its range.
enum class material_value : std::uint8_t { base_red, base_green, base_blue, base_alpha, metallic, emissive_strength };

// What a refusal is about. The index counts inside the table. The primitives of all meshes are one table, and so are
// the samplers of all animations.
struct subject {
    gltf_table table = gltf_table::file;
    std::uint32_t index = 0;
};

// found is the offending number, or for a check over elements the first element that fails it.
struct refusal {
    refusal_reason reason;
    gltf_table table;
    std::uint32_t index;
    std::uint64_t found;
    std::uint64_t bound;
    friend bool operator==(const refusal&, const refusal&) = default;
};

struct joint_influence {
    std::array<float, 4> indices;
    std::uint32_t part;
    std::uint32_t vertex;
};

class refused final : public std::exception {
  public:
    explicit refused(const refusal& record, std::optional<joint_influence> influence = std::nullopt) noexcept
        : record_(record), influence_(influence) {}
    [[nodiscard]] const refusal& record() const noexcept { return record_; }
    [[nodiscard]] const std::optional<joint_influence>& influence() const noexcept { return influence_; }
    [[nodiscard]] const char* what() const noexcept override { return "The glTF reader refused the file"; }

  private:
    refusal record_;
    std::optional<joint_influence> influence_;
};

[[noreturn]] inline void refuse(refusal_reason reason, subject at, std::uint64_t found = 0, std::uint64_t bound = 0) {
    throw refused({reason, at.table, at.index, found, bound});
}

} // namespace khaoz::render::gltf
