#pragma once

#include "map_prefab_inventory_trace.hpp"
#include "worlddata/map/scene_acquisition.hpp"

#include <doctest/doctest.h>

#include <array>
#include <charconv>
#include <cstdint>
#include <memory>
#include <string>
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

inline captured_scene capture(std::string_view path, const map::scene_scope& scope, std::string_view assets_name) {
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

inline captured_scene capture_window(std::string_view name, bool border, map::scene_acquisition_admission* shared) {
    const bool roof_union = name == "shore-union";
    auto opened = roof_union
                      ? map::open_map::from_file("fixtures/map/placement-cell-roof-union.json")
                      : map::open_map::from_folder(std::string("fixtures/map/maps/").append(name).append("/tiled"));
    REQUIRE(std::holds_alternative<std::unique_ptr<map::open_map>>(opened));
    auto document = std::get<std::unique_ptr<map::open_map>>(std::move(opened));
    const auto lease = document->lease();
    const auto& root = *lease.picture().root;
    auto graph = roof_union ? map_prefab_inventory_trace::placement_union_graph(root)
                            : map_prefab_inventory_trace::source(root, name);
    auto assets = map::verify_assets(std::move(graph));
    REQUIRE(std::holds_alternative<std::shared_ptr<const map::verified_assets>>(assets));
    auto captured = map::scene_generation::capture(
        *document, std::get<std::shared_ptr<const map::verified_assets>>(std::move(assets)));
    REQUIRE(std::holds_alternative<std::shared_ptr<const map::scene_generation>>(captured));
    auto scope = full_window();
    if (border) {
        scope.draw = name == "cave" ? map::scene_box{2, -64, 2.5, 6, 32, 3.5} : map::scene_box{-1, -64, -1, 2, 32, 2};
        scope.surfaces.minimum = {static_cast<float>(scope.draw.min_x), static_cast<float>(scope.draw.min_z)};
        scope.surfaces.maximum = {static_cast<float>(scope.draw.max_x), static_cast<float>(scope.draw.max_z)};
    }
    auto selected = map::acquire_scene(
        *document, std::get<std::shared_ptr<const map::scene_generation>>(std::move(captured)), scope, {}, {}, shared);
    REQUIRE(selected.scene);
    return {std::move(document), std::move(selected)};
}

inline std::uint64_t trace_number(std::string_view field) {
    std::uint64_t value{};
    const auto result = std::from_chars(field.data(), field.data() + field.size(), value);
    REQUIRE(result.ec == std::errc{});
    REQUIRE(result.ptr == field.data() + field.size());
    return value;
}

} // namespace map_placement_trace
