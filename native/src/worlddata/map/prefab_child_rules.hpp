#pragma once

#include "prefab_records.hpp"
#include "refusal_findings.hpp"

namespace khaoz::worlddata::map {

using prefab_child_refusal = std::variant<refusal, findings_refusal>;

[[nodiscard]] std::optional<prefab_child_refusal> validate_prefab_child(const prefab_child& child) noexcept;

/// Asset validation checks target syntax after the child and immediately before walking and binding slots.
[[nodiscard]] std::optional<refusal> validate_prefab_slot_targets(const prefab_child& child) noexcept;

} // namespace khaoz::worlddata::map
