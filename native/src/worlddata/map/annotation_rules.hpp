#pragma once

#include "building_records.hpp"
#include "refusal_findings.hpp"

namespace khaoz::worlddata::map {

[[nodiscard]] std::optional<refusal> validate_prefab_reference(const prefab_reference& value,
                                                               std::string_view path = {}) noexcept;
[[nodiscard]] std::optional<refusal> validate_light(const prefab_light& value) noexcept;
[[nodiscard]] std::optional<refusal> validate_light_shadow_exclusion(const prefab_shadow_exclusion& value,
                                                                     bool has_owner) noexcept;
[[nodiscard]] std::optional<findings_refusal> validate_marker(const prefab_marker& value) noexcept;
[[nodiscard]] std::optional<refusal> validate_roof_link(const prefab_roof_link& value) noexcept;
[[nodiscard]] std::optional<refusal> validate_roof_group(const prefab_roof_group& value) noexcept;
[[nodiscard]] std::optional<refusal> validate_roof_reference(const prefab_reference& value) noexcept;

} // namespace khaoz::worlddata::map
