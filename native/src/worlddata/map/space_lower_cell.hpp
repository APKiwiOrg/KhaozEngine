#pragma once

#include "space_refusal.hpp"

#include <optional>
#include <string_view>

namespace khaoz::worlddata::map {

enum class lower_cell_kind : std::uint8_t {
    physical,
    legacy_non_capture,
    known_hole,
    untagged_legacy,
    unavailable,
    invalid_recipe,
};

inline constexpr std::string_view legacy_exterior_policy = "kemap/legacy-exterior/1";

struct space_legacy_tag {
    patch_key_view patch;
    std::int32_t slot;
    std::string_view policy = legacy_exterior_policy;
};

struct lower_cell_classification {
    lower_cell_kind kind;
    patch_key_view patch;
    std::int32_t slot;
    std::optional<space_legacy_tag> tag;
    std::optional<space_refusal> failure;
};

[[nodiscard]] std::optional<space_refusal> check_legacy_exterior(std::string_view id, const space_footprint& footprint,
                                                                 std::string_view space, const space_record& record,
                                                                 const effective_surface* surface) noexcept;

/// Classifies a support floor or legacy exterior bound before it is compiled.
[[nodiscard]] lower_cell_classification classify_lower_cell(const map_effective_view& view, std::string_view id,
                                                            const space_footprint& footprint,
                                                            lattice_cell cell) noexcept;

[[nodiscard]] lower_cell_classification classify_lower_patch(std::string_view id, const space_footprint& footprint,
                                                             const ground_surface& surface,
                                                             const surface_patch_view& patch,
                                                             std::int32_t slot) noexcept;

} // namespace khaoz::worlddata::map
