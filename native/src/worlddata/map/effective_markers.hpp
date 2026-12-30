#pragma once

#include "effective_children.hpp"

namespace khaoz::worlddata::map {

struct effective_marker_candidate {
    const prefab_marker* value;
    std::optional<effective_transform> frame;
    std::optional<std::string_view> instance;
};

using effective_marker_capture = std::variant<std::vector<effective_marker_candidate>, refusal>;

/// Captures borrowed root markers and remapped children before any support queries.
[[nodiscard]] effective_marker_capture capture_effective_markers(std::span<const prefab_marker> authored,
                                                                 std::span<const standalone_transform> poses,
                                                                 std::span<const prefab_binding_transfer> transfers,
                                                                 std::span<const effective_child> children) noexcept;

} // namespace khaoz::worlddata::map
