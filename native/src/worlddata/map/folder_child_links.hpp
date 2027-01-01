#pragma once

#include "folder_pages.hpp"
#include "prefab_records.hpp"
#include "refusal.hpp"

#include <functional>
#include <optional>
#include <string_view>

namespace khaoz::worlddata::map {

/// What format 9 calls the kind that a child of a building can have. It throws json::read_error for another word.
[[nodiscard]] thing_kind kind_of_child(std::string_view name);

/// A name that a child of a building or of a model holds.
struct child_link {
    thing_kind kind;
    std::string_view id;
    /// The patch in which the child looks for a record. A room under an object or a marker has none.
    std::optional<patch_key_view> patch{};
};

/// Gives each name that a living child holds under its names in the world: all that scene_dependencies follows, the
/// floors of single points and storeys. A name can come more than once.
void each_child_link(const prefab_child& child, const std::function<void(const child_link&)>& work);

} // namespace khaoz::worlddata::map
