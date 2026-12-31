#pragma once

#include "resource_transforms.hpp"
#include "scene_bounds.hpp"
#include "scene_dependencies.hpp"

#include <optional>
#include <span>
#include <string_view>

namespace khaoz::worlddata::map {

/// One thing of a captured map with the names that the capture follows. The views hold for the call.
struct observed_thing {
    /// The object, building, light, marker, roof or water body that the thing belongs to.
    scene_dependency_key owner;
    const prefab_child& child;
    const effective_transform& pose;
    std::span<const scene_dependency_key> followed;
    /// Empty when the capture knows no box of the thing alone.
    const std::optional<scene_box>& box;
};

/// Whoever has the target leads back to whoever has the source, which names it.
struct observed_back {
    scene_dependency_key source;
    scene_dependency_key target;
};

/// Sees every owned thing while a map is captured. It must not throw.
struct scene_observer {
    void* context = nullptr;
    void (*thing)(void*, const observed_thing&) noexcept = nullptr;
    /// The roofs of one standing building after its own changes.
    void (*roofs)(void*, std::string_view instance, std::span<const prefab_reference>) noexcept = nullptr;
    void (*back)(void*, const observed_back&) noexcept = nullptr;
    /// Every thing has been seen. Only the place of the lights and the links back are still to come.
    void (*all_seen)(void*) noexcept = nullptr;
};

} // namespace khaoz::worlddata::map
