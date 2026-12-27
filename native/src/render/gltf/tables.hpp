#pragma once

#include "refusal.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <vector>

// The tables of a document as far as the checks of its bytes need them. Numbers are as the file states them, and
// every index between tables is already checked.
namespace khaoz::render::gltf {

template <gltf_table Table> class table_index {
  public:
    [[nodiscard]] static table_index check(std::uint64_t value, std::size_t size, subject at) {
        if (value >= size)
            refuse(refusal_reason::index_out_of_range, at, value, size);
        return table_index{static_cast<std::uint32_t>(value)};
    }
    [[nodiscard]] std::uint32_t get() const noexcept { return value_; }
    friend auto operator<=>(const table_index&, const table_index&) = default;

  private:
    explicit table_index(std::uint32_t value) noexcept : value_(value) {}
    std::uint32_t value_;
};

using buffer_index = table_index<gltf_table::buffers>;
using view_index = table_index<gltf_table::buffer_views>;
using accessor_index = table_index<gltf_table::accessors>;
using mesh_index = table_index<gltf_table::meshes>;
using node_index = table_index<gltf_table::nodes>;
using skin_index = table_index<gltf_table::skins>;

enum class component_type : std::uint16_t { i8 = 5120, u8 = 5121, i16 = 5122, u16 = 5123, u32 = 5125, f32 = 5126 };
enum class element_type : std::uint8_t { scalar, vec2, vec3, vec4, mat2, mat3, mat4 };
enum class view_target : std::uint8_t { none, vertices, indices };

[[nodiscard]] constexpr std::uint32_t component_bytes(component_type type) noexcept {
    switch (type) {
    case component_type::i8:
    case component_type::u8:
        return 1;
    case component_type::i16:
    case component_type::u16:
        return 2;
    case component_type::u32:
    case component_type::f32:
        break;
    }
    return 4;
}

// Columns are not padded to four bytes, which is how the loader of today measures a matrix.
[[nodiscard]] constexpr std::uint32_t component_count(element_type type) noexcept {
    constexpr std::array<std::uint32_t, 7> counts{1, 2, 3, 4, 4, 9, 16};
    return counts[static_cast<std::size_t>(type)];
}

struct buffer_view_row {
    buffer_index buffer;
    std::uint64_t offset = 0;
    std::uint64_t length = 0;
    std::uint64_t stride = 0; // zero when the file states none
    view_target target = view_target::none;
};

struct sparse_row {
    std::uint64_t count = 0;
    view_index key_view;
    std::uint64_t key_offset = 0;
    component_type key_type = component_type::u16;
    view_index value_view;
    std::uint64_t value_offset = 0;
};

struct accessor_row {
    std::optional<view_index> view;
    std::optional<std::uint64_t> offset;
    component_type component = component_type::f32;
    element_type element = element_type::scalar;
    bool normalized = false;
    std::uint64_t count = 0;
    std::optional<sparse_row> sparse;
    // Parsed as double and narrowed where they are compared, which is how the loader of today rounds them.
    std::vector<double> min;
    std::vector<double> max;
};

enum class attribute_semantic : std::uint8_t {
    position,
    normal,
    tangent,
    joints_0,
    joints_1,
    weights_0,
    weights_1,
    other
};

struct attribute_row {
    attribute_semantic semantic = attribute_semantic::other;
    accessor_index accessor;
};

struct primitive_row {
    std::vector<attribute_row> attributes;
    std::optional<accessor_index> indices;
    std::uint32_t mode = 4;
};

struct mesh_row {
    std::vector<primitive_row> primitives;
};

// Matrices are in the order of the file, so the first four numbers are the first column.
using matrix_values = std::array<float, 16>;

struct node_row {
    std::optional<matrix_values> matrix;
    std::optional<std::array<float, 3>> translation;
    std::optional<std::array<float, 4>> rotation;
    std::optional<std::array<float, 3>> scale;
    std::vector<node_index> children;
    std::optional<mesh_index> mesh;
    std::optional<skin_index> skin;
    std::size_t morph_weights = 0;
};

struct scene_row {
    std::vector<node_index> roots;
};

struct skin_row {
    std::vector<node_index> joints;
    std::optional<accessor_index> inverse_binds;
};

struct sampler_row {
    accessor_index input;
    accessor_index output;
    bool cubic = false;
};

struct image_row {
    std::optional<view_index> view; // an image with a uri has none
};

struct document_tables {
    std::vector<buffer_view_row> views;
    std::vector<accessor_row> accessors;
    std::vector<mesh_row> meshes;
    std::vector<node_row> nodes;
    std::vector<scene_row> scenes;
    std::vector<skin_row> skins;
    std::vector<sampler_row> animation_samplers;
    std::vector<image_row> images;
    bool quantized = false; // KHR_mesh_quantization is required
};

} // namespace khaoz::render::gltf
