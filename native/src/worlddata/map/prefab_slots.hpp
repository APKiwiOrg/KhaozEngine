#pragma once

#include "prefab_walk.hpp"

namespace khaoz::worlddata::map {

inline constexpr std::string_view prefab_parent_id = "$parent";

struct prefab_slot_anchor {
    bool matches = false;
    std::optional<refusal_key> actual;
};

struct prefab_slot_targets {
    const void* context = nullptr;
    bool (*has)(const void*, prefab_child_key) noexcept = nullptr;
    bool (*has_patch)(const void*, patch_key_view) noexcept = nullptr;
    std::optional<patch_key_view> (*anchor)(const void*, std::string_view) noexcept = nullptr;
    std::optional<prefab_transform> (*pose)(const void*, prefab_child_key) noexcept = nullptr;
    bool (*deferred)(const void*, prefab_child_key) noexcept = nullptr;
    prefab_slot_anchor (*compare_anchor)(const void*, std::string_view, patch_key_view) noexcept = nullptr;
};

/// Checks the child's scoped references against the targets visible in its asset.
[[nodiscard]] std::optional<refusal> validate_prefab_slots(const prefab_child& child,
                                                           const prefab_slot_targets& targets,
                                                           std::optional<prefab_transform> record_pose = {},
                                                           std::optional<std::string_view> resource_id = {}) noexcept;

/// Checks a support resource's scoped references after its surfaces and patches have been admitted.
[[nodiscard]] std::optional<refusal>
validate_support_slots(std::span<const prefab_reference_slot> slots, const prefab_slot_targets& targets,
                       std::span<const prefab_surface> surfaces, std::span<const surface_patch> patches,
                       const std::optional<record_ref>& space, std::string_view resource_id) noexcept;

} // namespace khaoz::worlddata::map
