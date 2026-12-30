#pragma once

#include "prefab_identity.hpp"
#include "refusal_findings.hpp"

#include <cstdint>
#include <optional>
#include <span>
#include <variant>

namespace khaoz::worlddata::map {

struct prefab_set_records;

struct numeric_ownership {
    std::int64_t maximum;
    std::optional<findings_refusal> findings;
};

using numeric_ownership_result = std::variant<numeric_ownership, refusal>;

[[nodiscard]] numeric_ownership_result validate_numeric_ownership(const prefab_set_records* set,
                                                                  std::int64_t high_water_mark,
                                                                  std::span<const prefab_identity_placement> placements,
                                                                  bool require_high_water = true) noexcept;

[[nodiscard]] numeric_ownership_result validate_numeric_ownership(const map_root& root,
                                                                  std::span<const prefab_identity_placement> placements,
                                                                  bool require_high_water = true) noexcept;

} // namespace khaoz::worlddata::map
