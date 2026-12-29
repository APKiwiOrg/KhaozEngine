#include "checked.hpp"
#include "limits.hpp"
#include "read_context.hpp"
#include "uri.hpp"

#include <array>
#include <utility>

namespace khaoz::render::gltf {
namespace {

constexpr std::array<std::string_view, 2> buffer_media{"application/gltf-buffer", "application/octet-stream"};

component_type component_of(json_node value, subject at) {
    const std::uint32_t code = to_u32(value, at);
    for (const component_type type : {component_type::i8, component_type::u8, component_type::i16, component_type::u16,
                                      component_type::u32, component_type::f32}) {
        if (code == static_cast<std::uint32_t>(type))
            return type;
    }
    refuse(refusal_reason::json_unknown_value, at, code);
}

element_type element_of(json_node value, subject at) {
    constexpr std::array<std::string_view, 7> names{"SCALAR", "VEC2", "VEC3", "VEC4", "MAT2", "MAT3", "MAT4"};
    const std::string_view text = to_text(value, at);
    for (std::size_t index = 0; index < names.size(); ++index) {
        if (text == names[index])
            return static_cast<element_type>(index);
    }
    refuse(refusal_reason::json_unknown_value, at);
}

view_target target_of(json_node value, subject at) {
    const std::uint32_t code = to_u32(value, at);
    if (code == 34962)
        return view_target::vertices;
    if (code == 34963)
        return view_target::indices;
    refuse(refusal_reason::json_unknown_value, at, code);
}

attribute_semantic semantic_of(std::string_view name) noexcept {
    constexpr std::array<std::string_view, 9> names{"POSITION",  "NORMAL",    "TANGENT",    "JOINTS_0", "JOINTS_1",
                                                    "WEIGHTS_0", "WEIGHTS_1", "TEXCOORD_0", "COLOR_0"};
    for (std::size_t index = 0; index < names.size(); ++index) {
        if (name == names[index])
            return static_cast<attribute_semantic>(index);
    }
    return attribute_semantic::other;
}

buffer_row read_buffer(json_node entry, read_context& context, subject at) {
    buffer_row row;
    row.length = u32_or(entry, "byteLength", 0, at);
    if (row.length == 0)
        refuse(refusal_reason::buffer_empty, at);
    const std::optional<std::string_view> uri = uri_of(entry, at);
    if (!uri) {
        if (!context.document.binary)
            refuse(refusal_reason::buffer_without_data, at);
        row.source.origin = byte_origin::binary_chunk;
    } else if (is_data_uri(*uri)) {
        row.source.origin = byte_origin::data_uri;
        row.source.data = decode_data_uri(*uri, buffer_media, at);
    } else {
        row.source = external_source(*uri, context, at);
    }
    return row;
}

buffer_view_row read_view(json_node entry, const read_context& context, subject at) {
    buffer_view_row row{index_or_first<buffer_index>(entry, "buffer", context.sizes.buffers, at)};
    row.length = u32_or(entry, "byteLength", 0, at);
    row.offset = u32_or(entry, "byteOffset", 0, at);
    if (const auto stride = member(entry, "byteStride")) {
        row.stride = to_u32(*stride, at);
        // A stated stride of zero is no stride of the format, unlike an absent one.
        if (row.stride == 0)
            refuse(refusal_reason::view_stride_invalid, at, 0, 252);
    }
    if (const auto target = member(entry, "target"))
        row.target = target_of(*target, at);
    return row;
}

sparse_row read_sparse(json_node entry, const read_context& context, subject at) {
    require_object(entry, at);
    const json_node keys = required_member(entry, "indices", value_kind::object, at);
    const json_node values = required_member(entry, "values", value_kind::object, at);
    require_object(keys, at);
    require_object(values, at);
    const std::size_t views = context.sizes.views;
    return {u32_or(entry, "count", 0, at),
            index_or_first<view_index>(keys, "bufferView", views, at),
            u32_or(keys, "byteOffset", 0, at),
            component_of(required_member(keys, "componentType", value_kind::number, at), at),
            index_or_first<view_index>(values, "bufferView", views, at),
            u32_or(values, "byteOffset", 0, at)};
}

std::vector<double> bounds_of(json_node entry, std::string_view name, const read_context& context, subject at) {
    std::vector<double> result;
    if (const auto values = member(entry, name)) {
        for_each_entry(*values, at, [&](std::uint32_t, json_node value) {
            require_within({refusal_reason::accessor_bounds_size, 16}, result.size() + 1, at);
            result.push_back(context.numbers.to_double(value, at));
        });
    }
    return result;
}

accessor_row read_accessor(json_node entry, const read_context& context, subject at) {
    accessor_row row;
    row.view = optional_index<view_index>(entry, "bufferView", context.sizes.views, at);
    if (const auto offset = member(entry, "byteOffset"))
        row.offset = to_u32(*offset, at);
    row.component = component_of(required_member(entry, "componentType", value_kind::number, at), at);
    row.element = element_of(required_member(entry, "type", value_kind::string, at), at);
    if (const auto normalized = member(entry, "normalized"))
        row.normalized = to_bool(*normalized, at);
    row.count = u32_or(entry, "count", 0, at);
    if (const auto sparse = member(entry, "sparse"))
        row.sparse = read_sparse(*sparse, context, at);
    row.min = bounds_of(entry, "min", context, at);
    row.max = bounds_of(entry, "max", context, at);
    return row;
}

primitive_row read_primitive(json_node entry, const read_context& context, subject at) {
    primitive_row row;
    const std::size_t accessors = context.sizes.accessors;
    // The loader of today refuses a primitive or a morph target that names no attribute.
    const std::optional<json_node> attributes = member(entry, "attributes");
    if (attributes)
        require_object(*attributes, at);
    if (!attributes || attributes->size() == 0)
        refuse(refusal_reason::primitive_attributes_empty, at);
    require_within(limits::attributes, attributes->size(), at);
    attributes->for_each_member([&](std::string_view name, json_node value) {
        row.attributes.push_back({semantic_of(name), to_index<accessor_index>(value, accessors, at)});
    });
    row.indices = optional_index<accessor_index>(entry, "indices", accessors, at);
    row.material = optional_index<material_index>(entry, "material", context.sizes.materials, at);
    row.mode = u32_or(entry, "mode", 4, at);
    if (const auto targets = member(entry, "targets")) {
        for_each_entry(*targets, at, [&](std::uint32_t position, json_node target) {
            require_object(target, at);
            if (target.size() == 0)
                refuse(refusal_reason::morph_target_empty, at, position);
            target.for_each_member(
                [&](std::string_view, json_node value) { (void)to_index<accessor_index>(value, accessors, at); });
            ++row.morph_targets;
        });
    }
    return row;
}

mesh_row read_mesh(json_node entry, const read_context& context, subject at, std::uint32_t& primitives) {
    mesh_row row;
    row.name = label_of(entry, "name", at);
    for_each_entry(required_member(entry, "primitives", value_kind::array, at), at,
                   [&](std::uint32_t, json_node primitive) {
                       const subject which{gltf_table::primitives, primitives};
                       require_within(limits::primitives, std::uint64_t{primitives} + 1, which);
                       require_object(primitive, which);
                       row.primitives.push_back(read_primitive(primitive, context, which));
                       if (row.primitives.back().morph_targets != row.primitives.front().morph_targets)
                           refuse(refusal_reason::mesh_morph_targets_differ, which, row.primitives.back().morph_targets,
                                  row.primitives.front().morph_targets);
                       ++primitives;
                   });
    if (const auto weights = member(entry, "weights")) {
        for_each_entry(*weights, at, [&](std::uint32_t, json_node value) {
            row.weights.push_back(context.numbers.to_narrowed(value, at));
        });
        if (row.weights.size() != row.primitives.front().morph_targets)
            refuse(refusal_reason::mesh_morph_weights_count, at, row.weights.size(),
                   row.primitives.front().morph_targets);
    }
    return row;
}

} // namespace

void read_buffers_and_accessors(json_node root, read_context& context) {
    document_tables& tables = context.document.tables;
    // What the file declares is bounded before anybody reads a file for it.
    checked declared{0};
    for_each_row(root, "buffers", gltf_table::buffers, [&](json_node entry, subject at) {
        tables.buffers.push_back(read_buffer(entry, context, at));
        declared = declared + tables.buffers.back().length;
        require_within(limits::buffer_bytes, declared.value(at), at);
    });
    for_each_row(root, "bufferViews", gltf_table::buffer_views,
                 [&](json_node entry, subject at) { tables.views.push_back(read_view(entry, context, at)); });
    for_each_row(root, "accessors", gltf_table::accessors,
                 [&](json_node entry, subject at) { tables.accessors.push_back(read_accessor(entry, context, at)); });
}

void read_meshes(json_node root, read_context& context) {
    std::uint32_t primitives = 0;
    for_each_row(root, "meshes", gltf_table::meshes, [&](json_node entry, subject at) {
        context.document.tables.meshes.push_back(read_mesh(entry, context, at, primitives));
    });
}

} // namespace khaoz::render::gltf
