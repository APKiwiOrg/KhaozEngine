#pragma once

#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/scene_acquisition.hpp"

#include <doctest/doctest.h>

#include <array>
#include <memory>
#include <string_view>
#include <utility>
#include <variant>

namespace map_placement_trace {

namespace map = khaoz::worlddata::map;

inline constexpr std::array scene_roles{map::surface_role::support_floor, map::surface_role::ceiling,
                                        map::surface_role::paint_override};

struct captured_scene {
    std::unique_ptr<map::open_map> document;
    map::scene_acquisition_result window;
};

inline map::scene_scope full_window() {
    map::scene_scope scope{};
    scope.surfaces.roles = scene_roles;
    scope.surfaces.minimum = {-8.0F, -8.0F};
    scope.surfaces.maximum = {16.0F, 12.0F};
    scope.draw = {-8, -64, -8, 16, 32, 12};
    scope.channels = map::scene_channels::all;
    return scope;
}

inline captured_scene capture(std::string_view path, std::string_view assets_name, const map::scene_scope& scope) {
    auto opened = map::open_map::from_file(path);
    REQUIRE(std::holds_alternative<std::unique_ptr<map::open_map>>(opened));
    auto document = std::get<std::unique_ptr<map::open_map>>(std::move(opened));
    auto assets =
        map::verify_assets(map_prefab_inventory_trace::source(*document->lease().picture().root, assets_name));
    REQUIRE(std::holds_alternative<std::shared_ptr<const map::verified_assets>>(assets));
    auto captured = map::scene_generation::capture(
        *document, std::get<std::shared_ptr<const map::verified_assets>>(std::move(assets)));
    REQUIRE(std::holds_alternative<std::shared_ptr<const map::scene_generation>>(captured));
    auto result = map::acquire_scene(
        *document, std::get<std::shared_ptr<const map::scene_generation>>(std::move(captured)), scope);
    REQUIRE(result.scene);
    return {std::move(document), std::move(result)};
}

} // namespace map_placement_trace
