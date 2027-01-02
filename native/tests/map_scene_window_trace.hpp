#pragma once

#include "worlddata/map/open_map.hpp"
#include "worlddata/map/scene_acquisition.hpp"

#include <array>
#include <memory>
#include <span>
#include <string>
#include <string_view>
#include <vector>

/// The recorded windows of scenes, which the managed engine has written, and their comparison with native ones.
namespace map_scene_trace {

using namespace khaoz::worlddata::map;

inline constexpr std::array scene_roles{surface_role::support_floor, surface_role::ceiling,
                                        surface_role::paint_override};

/// The window that a row asks for.
struct window_scope {
    explicit window_scope(std::span<const std::string_view> row);

    scene_scope value{};
    std::vector<std::string> spaces;
    std::vector<std::string_view> names;
};

[[nodiscard]] std::string_view status_name(scoped_scene_status value);
/// A seat at one point, from its recorded text.
[[nodiscard]] space_scope point_seat(float x, float z);
[[nodiscard]] std::vector<space_scope> point_seats(std::string_view json);
void compare_witness(const scene_acquisition_result& result, std::span<const std::string_view> row);
void compare_product(const scoped_scene& value, std::span<const std::string_view> row);
[[nodiscard]] std::shared_ptr<const scene_generation> capture(const open_map& map, std::string_view scene);

} // namespace map_scene_trace
