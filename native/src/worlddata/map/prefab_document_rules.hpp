#pragma once

#include "map_root.hpp"
#include "prefab_child_rules.hpp"

namespace khaoz::worlddata::map {

/// Validates authored prefab sections without resolving the asset closure.
[[nodiscard]] std::optional<prefab_child_refusal> validate_prefab_document(const map_root& document) noexcept;

} // namespace khaoz::worlddata::map
