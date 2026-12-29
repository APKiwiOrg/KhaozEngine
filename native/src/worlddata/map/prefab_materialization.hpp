#pragma once

#include "verified_assets.hpp"

namespace khaoz::worlddata::map {

/// Checks materialized definitions and ownership without a resource graph.
[[nodiscard]] std::optional<refusal> validate_materialization_structure(const prefab_asset& asset) noexcept;
[[nodiscard]] std::optional<refusal> validate_materialization_structure(const prefab_asset& asset,
                                                                        const prefab_reuse* reuse) noexcept;

/// Checks materialized definitions, advertised attachment edges and their resource pins.
[[nodiscard]] std::optional<refusal> validate_prefab_materializations(const prefab_asset& asset,
                                                                      const verified_assets& assets) noexcept;
[[nodiscard]] std::optional<refusal> validate_prefab_materializations(const prefab_asset& asset,
                                                                      const verified_assets& assets,
                                                                      const prefab_reuse* reuse) noexcept;

} // namespace khaoz::worlddata::map
