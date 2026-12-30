#pragma once

#include "effective_annotations.hpp"
#include "roof_intent.hpp"
#include "support_selection.hpp"

namespace khaoz::worlddata::map {

struct effective_marker_height {
    std::string_view mode;
    std::optional<prefab_placement_binding> binding;
    std::optional<support_face_key> face;
    std::optional<std::string_view> space;
    std::optional<record_ref> via;
    std::optional<float> world_y;
};

struct effective_marker {
    const prefab_marker* value;
    exact_point point;
    float yaw;
    std::optional<std::string_view> instance;
    std::optional<effective_marker_height> height;
};

/// Hashes copied intent and resolved annotations in their product order.
[[nodiscard]] std::variant<std::string, refusal>
effective_annotations_digest(roof_intent_view roofs, std::span<const effective_annotation_light> lights,
                             std::span<const effective_marker> markers) noexcept;

} // namespace khaoz::worlddata::map
