#pragma once

#include "membership_coordinates.hpp"
#include "posed_surface.hpp"

#include <array>
#include <new>
#include <optional>
#include <span>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map {

[[nodiscard]] std::optional<resource_pose> pose_for(const std::optional<space_pose>& value) noexcept;
[[nodiscard]] const resource_pose* pose_ptr(const std::optional<resource_pose>& pose) noexcept;
[[nodiscard]] patch_key_view patch_for_cell(std::string_view surface, lattice_cell cell) noexcept;
[[nodiscard]] lattice_result<cell_polygon> authored_cell(const fp::FpScope& scope, const effective_surface& surface,
                                                         patch_key_view key, std::int32_t slot) noexcept;
[[nodiscard]] lattice_result<surface_cells> cells_at(const fp::FpScope& scope, const effective_surface& surface,
                                                     exact_xz point,
                                                     const map_effective_view* reads = nullptr) noexcept;
[[nodiscard]] lattice_result<std::optional<std::int32_t>> footprint_cell(const fp::FpScope& scope,
                                                                         const map_effective_view& view,
                                                                         const space_footprint& footprint,
                                                                         exact_xz point) noexcept;
[[nodiscard]] lattice_result<exact_point> placed_point(const fp::FpScope& scope, const effective_surface& surface,
                                                       exact_point local) noexcept;
[[nodiscard]] bool place_triangle(const fp::FpScope& scope, const resource_pose* pose, surface_triangle& triangle);
/// The value of an answer, or null where it refuses. A refusal that found no memory ends the question instead.
template <typename T, typename... Rest>
[[nodiscard]] const T* prepared_geometry_value(const std::variant<T, refusal, Rest...>& value) {
    if (const auto* error = std::get_if<refusal>(&value);
        error != nullptr && error->reason == refusal_reason::out_of_memory)
        throw std::bad_alloc{};
    return std::get_if<T>(&value);
}

[[nodiscard]] membership_rect polygon_extent(std::span<const exact_xz> vertices) noexcept;
[[nodiscard]] std::optional<lattice_cell> demand_coordinates(patch_key_view key, std::int32_t slot) noexcept;
[[nodiscard]] bool cells_touch(const fp::FpScope& scope, const cell_polygon& a, const cell_polygon& b) noexcept;

[[nodiscard]] constexpr exact_xz horizontal(exact_point point) noexcept { return {point.x, point.z}; }
[[nodiscard]] bool between(exact_value point, exact_value a, exact_value b) noexcept;
[[nodiscard]] bool on_segment(const fp::FpScope& scope, exact_xz point, exact_xz a, exact_xz b) noexcept;

} // namespace khaoz::worlddata::map
