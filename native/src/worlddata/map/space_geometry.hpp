#pragma once

#include "membership_coordinates.hpp"

#include <array>
#include <optional>
#include <span>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map {

enum class posed_geometry : std::uint8_t { not_built };

template <class T> using space_geometry_result = std::variant<T, refusal, exact_status, posed_geometry>;

[[nodiscard]] patch_key_view patch_for_cell(std::string_view surface, lattice_cell cell) noexcept;
[[nodiscard]] space_geometry_result<std::array<exact_xz, 4>> authored_cell(const effective_surface& surface,
    patch_key_view key, std::int32_t slot) noexcept;
[[nodiscard]] space_geometry_result<std::optional<std::int32_t>> footprint_cell(const map_effective_view& view,
    const space_footprint& footprint, exact_xz point) noexcept;

[[nodiscard]] constexpr exact_xz horizontal(exact_point point) noexcept { return {point.x, point.z}; }
[[nodiscard]] bool between(exact_value point, exact_value a, exact_value b) noexcept;
[[nodiscard]] bool on_segment(const fp::FpScope& scope, exact_xz point, exact_xz a, exact_xz b) noexcept;

} // namespace khaoz::worlddata::map
