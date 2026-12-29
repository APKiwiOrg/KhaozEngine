#pragma once

#include "json_values.hpp"
#include "work.hpp"

#include <cstddef>
#include <span>
#include <string_view>

// Checks over the whole JSON document, before any table is read.
namespace khaoz::render::gltf {

// The extension names the loader of today knows, sorted.
[[nodiscard]] bool known_extension(std::string_view name) noexcept;

// Refuses a member that stands twice in one object, anywhere, and an extension object whose name is not in used,
// which must be sorted. Members of extras and of unknown extensions are not asked for their extensions.
void check_tree(json_node root, std::span<const std::string_view> used, work_count& work);

// How deep objects and arrays nest in the text, which tells why a text that did not parse was refused.
[[nodiscard]] std::size_t nesting_of(std::string_view text) noexcept;

} // namespace khaoz::render::gltf
