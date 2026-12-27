#pragma once

#include <cstdint>
#include <exception>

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
    glb_binary_not_second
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
    scenes
};

// What a refusal is about. The index counts inside the table, and the primitives of all meshes are one table.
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

class refused final : public std::exception {
  public:
    explicit refused(const refusal& record) noexcept : record_(record) {}
    [[nodiscard]] const refusal& record() const noexcept { return record_; }
    [[nodiscard]] const char* what() const noexcept override { return "The glTF reader refused the file"; }

  private:
    refusal record_;
};

[[noreturn]] inline void refuse(refusal_reason reason, subject at, std::uint64_t found = 0, std::uint64_t bound = 0) {
    throw refused({reason, at.table, at.index, found, bound});
}

} // namespace khaoz::render::gltf
