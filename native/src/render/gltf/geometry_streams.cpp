#include "geometry_streams.hpp"

#include "accessor_layout.hpp"
#include "accessor_values.hpp"
#include "byte_view.hpp"
#include "common/matrix_inverse.hpp"
#include "finite.hpp"
#include "geometry_vertex.hpp"
#include "refusal.hpp"
#include "render/frame_math.hpp"
#include "tables.hpp"
#include "world_matrices.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>

namespace khaoz::render::gltf {
namespace {

frame_vec3 transform_direction(frame_vec3 value, const matrix_values& matrix, bool fused) noexcept {
    frame_vec3 result{};
    for (std::size_t lane = 0; lane < result.size(); ++lane) {
        const float first = matrix[lane] * value[0];
        const float second = frame_multiply_add(matrix[4 + lane], value[1], first, fused);
        result[lane] = frame_multiply_add(matrix[8 + lane], value[2], second, fused);
    }
    return result;
}

frame_vec3 transform_position(frame_vec3 value, const matrix_values& matrix, bool fused) noexcept {
    return transform_direction(value, matrix, fused) + frame_vec3{matrix[12], matrix[13], matrix[14]};
}

accessor_stream attribute_of(const primitive_row& primitive, attribute_semantic semantic, geometry_streams& streams,
                             subject at, element_type element) {
    const auto row = std::ranges::find(primitive.attributes, semantic, &attribute_row::semantic);
    if (row == primitive.attributes.end())
        return {};
    const auto stream = streams.bind(row->accessor);
    const bool widen_vec3 = element == element_type::vec4 && stream.shape->element == element_type::vec3;
    if ((stream.shape->view || stream.shape->sparse) && stream.shape->element != element && !widen_vec3)
        refuse(refusal_reason::attribute_format, at, static_cast<std::uint64_t>(semantic));
    return stream;
}

} // namespace

matrix_values accessor_stream::matrix_at(std::uint32_t index) const {
    matrix_values value{};
    if (!shape->view)
        return value;
    const auto offset = std::uint64_t{index} * shape->stride;
    const auto width = component_bytes(shape->component);
    for (std::uint32_t lane = 0; lane < value.size(); ++lane)
        value[lane] = decode(load_component(shape->base, offset + std::uint64_t{lane} * width, shape->component),
                             shape->component, shape->normalized);
    return value;
}

frame_vec4 accessor_stream::vector_at(std::uint32_t index) const {
    if (!shape)
        return {};
    const auto replacement = sparse.empty() ? not_replaced : sparse[index];
    const auto* overlay = shape->sparse && replacement != not_replaced ? &*shape->sparse : nullptr;
    if (!shape->view && !overlay)
        return {};

    const byte_view& bytes = overlay ? overlay->values : shape->base;
    const auto offset =
        overlay ? std::uint64_t{replacement} * shape->element_bytes : std::uint64_t{index} * shape->stride;
    const auto width = component_bytes(shape->component);
    const auto lanes = std::min(component_count(shape->element), std::uint32_t{4});
    frame_vec4 value{0, 0, 0, shape->element == element_type::vec3 ? 1.0F : 0.0F};
    for (std::uint32_t lane = 0; lane < lanes; ++lane)
        value[lane] = decode(load_component(bytes, offset + std::uint64_t{lane} * width, shape->component),
                             shape->component, shape->normalized);
    return value;
}

std::uint32_t accessor_stream::index_at(std::uint32_t index) const {
    if (!shape)
        return index;
    if (!shape->view)
        return 0;
    return static_cast<std::uint32_t>(
        load_component(shape->base, std::uint64_t{index} * shape->stride, shape->component));
}

accessor_stream geometry_streams::bind(accessor_index index) {
    const auto& shape = accessors_[index.get()];
    auto& changed = replacements_[index.get()];
    if (shape.sparse && changed.empty()) {
        const subject at{gltf_table::accessors, index.get()};
        work_.visit(std::uint64_t{shape.count} + shape.sparse->count, at);
        changed = replacements(shape, at);
    }
    return {&shape, changed};
}

corner_transform transform_for(const fp::FpScope& scope, const matrix_values& world, fp::runtime_math math) noexcept {
    corner_transform result{world, world, world == identity_matrix};
    if (result.identity)
        return result;
    if (const auto inverse = fp::invert_matrix(scope, std::bit_cast<fp::matrix_rows>(world), math)) {
        for (std::size_t row = 0; row < 4; ++row)
            for (std::size_t column = 0; column < 4; ++column)
                result.normal[4 * row + column] = (*inverse)[column][row];
    }
    return result;
}

mesh_corner primitive_stream::untransformed(std::uint32_t vertex) const {
    mesh_corner result;
    result.has_normal = normal.shape != nullptr;
    result.has_tangent = tangent.shape != nullptr;
    result.has_color = color.shape != nullptr;
    auto& value = result.value;
    const auto pos = position.vector_at(vertex);
    const auto norm = normal.vector_at(vertex);
    value.position = {pos[0], pos[1], pos[2]};
    value.normal = {norm[0], norm[1], norm[2]};
    const auto tex = uv.vector_at(vertex);
    value.uv = {tex[0], tex[1]};
    value.tangent = tangent.vector_at(vertex);
    value.color = base_color;
    if (result.has_color) {
        const auto paint = color.vector_at(vertex);
        for (std::size_t lane = 0; lane < paint.size(); ++lane)
            value.color[lane] *= paint[lane];
        if (!finite(value.color))
            refuse(refusal_reason::arithmetic_overflow, at, vertex);
    }
    return result;
}

mesh_corner primitive_stream::corner(std::uint32_t vertex, const corner_transform& transform, bool fused) const {
    auto result = untransformed(vertex);
    if (transform.identity)
        return result;

    auto& value = result.value;

    value.position = transform_position(value.position, transform.world, fused);
    if (result.has_normal) {
        const auto n = transform_direction(value.normal, transform.normal, fused);
        const float length = dot(n, n);
        if (length > 1e-12F)
            value.normal = n / std::sqrt(length);
    }
    if (result.has_tangent) {
        auto t = transform_direction(xyz(std::span{value.tangent}.first<3>()), transform.normal, fused);
        const float length = dot(t, t);
        if (length > 1e-12F)
            t = t / std::sqrt(length);
        value.tangent = {t[0], t[1], t[2], value.tangent[3]};
    }
    if (!finite(value.position) || !finite(value.normal) || !finite(value.tangent))
        refuse(refusal_reason::arithmetic_overflow, {gltf_table::nodes, transform.node}, vertex);
    return result;
}

frame_vec4 base_color(const document_tables& tables, std::optional<material_index> material,
                      std::span<const frame_vec4> supplied) noexcept {
    constexpr frame_vec4 grey{0.8F, 0.8F, 0.8F, 1.0F};
    if (!material)
        return grey;
    const auto index = material->get();
    if (!supplied.empty())
        return supplied[index];
    const auto& row = tables.materials[index];
    return row.metallic_roughness ? row.base_color_factor : grey;
}

triangle_stream bind_triangles(const primitive_row& primitive, geometry_streams& streams, std::uint32_t vertices,
                               subject at) {
    if (primitive.mode < 4)
        return {};

    triangle_stream result;
    if (primitive.indices)
        result.index = streams.bind(*primitive.indices);
    result.mode = primitive.mode;
    result.vertices = vertices;
    result.at = at;
    result.count = result.index.shape ? result.index.shape->count : vertices;
    if (result.count >= 3)
        result.triangle_count = result.mode == 4 ? result.count / 3 : result.count - 2;
    return result;
}

primitive_stream bind_primitive(const primitive_row& primitive, geometry_streams& streams, subject at,
                                frame_vec4 base_color) {
    primitive_stream result;
    result.position = attribute_of(primitive, attribute_semantic::position, streams, at, element_type::vec3);
    result.normal = attribute_of(primitive, attribute_semantic::normal, streams, at, element_type::vec3);
    result.tangent = attribute_of(primitive, attribute_semantic::tangent, streams, at, element_type::vec4);
    result.uv = attribute_of(primitive, attribute_semantic::texcoord_0, streams, at, element_type::vec2);
    result.color = attribute_of(primitive, attribute_semantic::color_0, streams, at, element_type::vec4);
    result.triangles = bind_triangles(primitive, streams, result.position.shape->count, at);
    result.at = at;
    result.base_color = base_color;
    return result;
}

} // namespace khaoz::render::gltf
