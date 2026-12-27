#pragma once

#include "gltf_test_support.hpp"
#include "render/gltf/content_checks.hpp"
#include "render/gltf/document.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <optional>
#include <span>
#include <utility>
#include <vector>

namespace khaoz::test::gltf {

using namespace khaoz::render::gltf;

// Tables over one buffer, built value by value. The hosts of these tests are little endian.
struct built_document {
    std::vector<std::byte> bytes;
    document_tables tables;

    template <class Index> static Index last(std::size_t size) { return Index::check(size - 1, size, {}); }

    view_index view(std::span<const std::byte> data, std::uint64_t stride = 0, view_target target = view_target::none) {
        bytes.resize((bytes.size() + 3) / 4 * 4);
        const std::uint64_t offset = bytes.size();
        bytes.insert(bytes.end(), data.begin(), data.end());
        tables.views.push_back({buffer_index::check(0, 1, {}), offset, data.size(), stride, target});
        return last<view_index>(tables.views.size());
    }

    template <class Value>
    view_index values(const std::vector<Value>& data, view_target target = view_target::none,
                      std::uint64_t stride = 0) {
        return view(std::as_bytes(std::span{data}), stride, target);
    }

    accessor_index add(accessor_row row) {
        tables.accessors.push_back(std::move(row));
        return last<accessor_index>(tables.accessors.size());
    }

    // An accessor over the whole of a new view of the values.
    template <class Value>
    accessor_index of(component_type component, element_type element, const std::vector<Value>& data,
                      view_target target = view_target::none, bool normalized = false) {
        accessor_row row;
        row.view = values(data, target);
        row.component = component;
        row.element = element;
        row.normalized = normalized;
        row.count = data.size() / component_count(element);
        return add(std::move(row));
    }

    accessor_index floats(element_type element, const std::vector<float>& data,
                          view_target target = view_target::none) {
        return of(component_type::f32, element, data, target);
    }

    checked_content check(work_count& work) const {
        const std::array<byte_view, 1> buffers{byte_view{bytes, {gltf_table::buffers, 0}}};
        return check_content(tables, buffers, work);
    }

    loaded_document load() {
        work_count admission;
        loaded_document document;
        document.content = check(admission);
        document.tables = std::move(tables);
        return document;
    }

    [[nodiscard]] std::optional<refusal> refused() const {
        work_count work;
        return refusal_of([&] { static_cast<void>(check(work)); });
    }
};

inline constexpr matrix_values identity{1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1};

inline node_index node(const built_document& document, std::uint32_t index) {
    return node_index::check(index, document.tables.nodes.size(), {});
}

// A skinned triangle: a root with a mesh node and a chain of two joints, one sampler and one image. Accessors are in
// the order of the members.
struct skinned_triangle : built_document {
    accessor_index position = floats(element_type::vec3, {0, 0, 0, 1, 0, 0, 0, 1, 0}, view_target::vertices);
    accessor_index normal = floats(element_type::vec3, {0, 0, 1, 0, 0, 1, 0, 0, 1}, view_target::vertices);
    accessor_index tangent = floats(element_type::vec4, {1, 0, 0, 1, 1, 0, 0, -1, 1, 0, 0, 1}, view_target::vertices);
    accessor_index joints = of(component_type::u8, element_type::vec4,
                               std::vector<std::uint8_t>{0, 1, 0, 0, 0, 1, 0, 0, 1, 0, 0, 0}, view_target::vertices);
    accessor_index weights =
        floats(element_type::vec4, {0.5F, 0.5F, 0, 0, 1, 0, 0, 0, 0.25F, 0.75F, 0, 0}, view_target::vertices);
    accessor_index indices =
        of(component_type::u16, element_type::scalar, std::vector<std::uint16_t>{0, 1, 2}, view_target::indices);
    accessor_index binds = floats(element_type::mat4, two_identities());
    accessor_index times = floats(element_type::scalar, {0, 1});
    accessor_index moves = floats(element_type::vec3, {0, 0, 0, 1, 1, 1});

    skinned_triangle() {
        primitive_row primitive;
        primitive.attributes = {{attribute_semantic::position, position},
                                {attribute_semantic::normal, normal},
                                {attribute_semantic::tangent, tangent},
                                {attribute_semantic::joints_0, joints},
                                {attribute_semantic::weights_0, weights}};
        primitive.indices = indices;
        tables.meshes.push_back({.primitives = {primitive}});
        tables.nodes.resize(4);
        tables.nodes[0].children = {node(*this, 1), node(*this, 2)};
        tables.nodes[1].mesh = mesh_index::check(0, 1, {});
        tables.nodes[1].skin = skin_index::check(0, 1, {});
        tables.nodes[2].children = {node(*this, 3)};
        tables.scenes.push_back({{node(*this, 0)}});
        tables.skins.push_back({.joints = {node(*this, 2), node(*this, 3)}, .inverse_binds = binds});
        tables.animation_samplers.push_back({times, moves, interpolation::linear});
        const std::vector<std::uint8_t> png{0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4};
        tables.images.push_back({.view = values(png)});
    }

    primitive_row& primitive() { return tables.meshes[0].primitives[0]; }
    accessor_row& row(accessor_index accessor) { return tables.accessors[accessor.get()]; }

    // The view an accessor of these tables reads through.
    buffer_view_row& view_of(accessor_index accessor) {
        return tables.views[present(tables.accessors[accessor.get()].view).get()];
    }

    // Writes one value into the data of an accessor, at a position counted in values from its start.
    template <class Value> void put(accessor_index accessor, std::size_t position_, Value value) {
        std::memcpy(bytes.data() + view_of(accessor).offset + position_ * sizeof(Value), &value, sizeof(Value));
    }

    static std::vector<float> two_identities() {
        std::vector<float> result;
        for (int matrix = 0; matrix < 2; ++matrix)
            result.insert(result.end(), identity.begin(), identity.end());
        return result;
    }
};

} // namespace khaoz::test::gltf
