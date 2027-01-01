#pragma once

#include "prefab_child_rules.hpp"
#include "verified_assets.hpp"

namespace khaoz::worlddata::map {

/// An absent suppression list uses the asset's rows, while an explicit empty list suppresses no edges.
[[nodiscard]] std::optional<prefab_child_refusal>
validate_prefab_asset(const prefab_asset& asset, const verified_assets* assets = nullptr,
                      std::optional<std::span<const prefab_local_materialization>> suppressed = {}) noexcept;

/// An absent dependency list permits all captured resources.
[[nodiscard]] std::optional<refusal>
validate_leaf_resources(std::span<const prefab_child> children, const verified_assets& assets,
                        std::optional<std::span<const std::string>> dependencies = {}) noexcept;

/// A history keeps removed children beside their replacements, so a room in it may have no ring.
[[nodiscard]] std::optional<prefab_child_refusal>
validate_prefab_asset(const prefab_asset& asset, const verified_assets* assets,
                      std::optional<std::span<const prefab_local_materialization>> suppressed,
                      const prefab_reuse* reuse, bool history = false) noexcept;

[[nodiscard]] std::optional<refusal> validate_leaf_resources(std::span<const prefab_child> children,
                                                             const verified_assets& assets,
                                                             std::optional<std::span<const std::string>> dependencies,
                                                             const prefab_reuse* reuse) noexcept;

} // namespace khaoz::worlddata::map
