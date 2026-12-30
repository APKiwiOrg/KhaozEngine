#pragma once

#include "prefab_records.hpp"

namespace khaoz::worlddata::map {

struct scene_dependency_key {
    std::string_view kind;
    std::string_view id;
};

struct scene_dependency_visitor {
    void* context;
    void (*visit)(void*, scene_dependency_key) noexcept;
};

/// Visits authored dependencies in discovery order, including repetitions.
[[nodiscard]] std::optional<refusal> scene_dependencies(const prefab_child& child,
                                                        scene_dependency_visitor visitor) noexcept;
void scene_binding_dependencies(const prefab_placement_binding& binding, scene_dependency_visitor visitor) noexcept;

} // namespace khaoz::worlddata::map
