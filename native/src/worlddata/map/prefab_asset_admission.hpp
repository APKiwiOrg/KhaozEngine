#pragma once

#include "prefab_asset_rules.hpp"

namespace khaoz::worlddata::map::prefab_admission {

/// Resolves closure-dependent targets after the same definition passed closure-free validation.
[[nodiscard]] std::optional<prefab_child_refusal>
validate_bound_asset(const prefab_asset& asset, const verified_assets& assets,
                     std::int64_t maximum_implicit_children = prefab_wire::limits{}.children) noexcept;

/// Checks resource pins after the definition's materialization structure has passed.
[[nodiscard]] std::optional<refusal> validate_materialization_pins(const prefab_asset& asset,
                                                                   const verified_assets& assets) noexcept;

} // namespace khaoz::worlddata::map::prefab_admission
