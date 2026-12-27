#pragma once

#include "document.hpp"
#include "json_values.hpp"

#include <cstddef>
#include <cstdint>
#include <functional>
#include <map>
#include <optional>
#include <string>
#include <string_view>

// What the readers of the tables share. Every index is checked against the size of its table where it is read.
namespace khaoz::render::gltf {

struct table_sizes {
    std::size_t buffers = 0;
    std::size_t views = 0;
    std::size_t accessors = 0;
    std::size_t images = 0;
    std::size_t textures = 0;
    std::size_t samplers = 0;
    std::size_t materials = 0;
    std::size_t meshes = 0;
    std::size_t nodes = 0;
    std::size_t skins = 0;
    std::size_t animations = 0;
    std::size_t scenes = 0;
    std::size_t cameras = 0;
};

struct read_context {
    number_reader numbers;
    table_sizes sizes;
    file_access access = file_access::files;
    opened_document& document;
    std::map<std::string, std::size_t> requested{}; // each path asked for, and its request
};

// Calls for each entry of the root table of this name, if the file has it. Every entry is an object.
void for_each_row(json_node root, std::string_view name, gltf_table table,
                  const std::function<void(json_node, subject)>& visit);

template <class Index> [[nodiscard]] Index to_index(json_node value, std::size_t size, subject at) {
    return Index::check(to_u32(value, at), size, at);
}

template <class Index>
[[nodiscard]] std::optional<Index> optional_index(json_node object, std::string_view name, std::size_t size,
                                                  subject at) {
    if (const auto value = member(object, name))
        return to_index<Index>(*value, size, at);
    return std::nullopt;
}

// A missing index means the first entry, as the loader of today reads it.
template <class Index>
[[nodiscard]] Index index_or_first(json_node object, std::string_view name, std::size_t size, subject at) {
    const auto value = member(object, name);
    return value ? to_index<Index>(*value, size, at) : Index::check(0, size, at);
}

[[nodiscard]] std::uint32_t u32_or(json_node object, std::string_view name, std::uint32_t fallback, subject at);
// The name of an entry, empty without one or with null.
[[nodiscard]] std::string label_of(json_node object, std::string_view name, subject at);
// The uri of an entry, when it has one that is not null.
[[nodiscard]] std::optional<std::string_view> uri_of(json_node object, subject at);
// A request for the file at an external uri.
[[nodiscard]] byte_source external_source(std::string_view uri, read_context& context, subject at);

void read_buffers_and_accessors(json_node root, read_context& context);
void read_meshes(json_node root, read_context& context);
void read_surfaces(json_node root, read_context& context);
void read_scene(json_node root, read_context& context);

} // namespace khaoz::render::gltf
