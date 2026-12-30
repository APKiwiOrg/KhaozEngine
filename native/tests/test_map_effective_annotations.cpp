#include "worlddata/map/effective_annotation_digest.hpp"
#include "worlddata/map/effective_markers.hpp"
#include "worlddata/map/effective_roofs.hpp"

#include <doctest/doctest.h>

#include <array>
#include <ostream>
#include <string_view>

namespace {

using namespace khaoz::worlddata::map;

template <typename T> effective_child child(const T& value, const prefab_child& payload, std::string_view kind) {
    return {.key = {kind, value.id},
            .instance = "building",
            .placement_owner = {},
            .pose = {0, 0, 0, 0, 1},
            .anchor = {},
            .asset_id = {},
            .numeric_id = {},
            .payload = &payload,
            .dependencies = {}};
}

prefab_light light(std::string_view id, std::optional<prefab_reference> owner = {}) {
    return {1, id, owner, {1, 2, 3}, {1, 0.5F, 0.25F}, 1, 2, false, {}};
}

prefab_marker marker(std::string_view id, std::string_view name) {
    return {1, id, name, {0, 0, 0}, 0, "Entry", false, {}, {}, {}, {}};
}

} // namespace

TEST_CASE("generated water and authored lights use the current resource frames" *
          doctest::test_suite("map_effective_annotations")) {
    const std::array rectangles{water_rect{0, 0, 2, 4}};
    const std::array vertices{lattice_address{1, 1, 2}, lattice_address{3, 1, 2}};
    const std::array rings{water_ring(vertices)};
    const std::array bodies{water_body{
        "pond", 2, "fresh", "water", {{{1, 2}, {1, 100}, row_direction::negative_z}, rectangles, rings}, {}, {}}};
    const std::array media{water_medium{"fresh", 0.5F}};
    const prefab_child pond{{"WaterBody", "pond"},
                            prefab_water_child{water_block::retain_views({}, bodies)},
                            {{0, 0, 0}, 0, 1},
                            {},
                            "WaterBody"};
    const auto lamp = light("child");
    const prefab_child lamp_child{{"Light", lamp.id}, lamp, {{0, 0, 0}, 0, 1}, {}, "Light"};
    const std::array children{child(lamp, lamp_child, "Light"), child(bodies[0], pond, "WaterBody")};
    const prefab_reference owner{"World", "Placement", "house"};
    const std::array authored{light("unframed"), light("owner", owner), light("explicit", owner)};
    const std::array poses{standalone_transform{"Placement", "house", {3, 8, 9, 0, 2}, {}},
                           standalone_transform{"Light", "explicit", {1, 2, 3, 0, 0.5}, {}},
                           standalone_transform{"Light", "child", {0, 7, 0, 0, 3}, {}},
                           standalone_transform{"WaterBody", "pond", {4, 5, 6, 0, 2}, {}}};
    CHECK_FALSE(std::get<effective_annotation_geometry>(build_effective_annotation_geometry({{}, {}, {}, {}})).water);
    const auto built =
        build_effective_annotation_geometry({effective_authored_water{media, {}}, authored, children, poses});
    REQUIRE(std::holds_alternative<effective_annotation_geometry>(built));
    const auto& result = std::get<effective_annotation_geometry>(built);
    const auto* water = result.water ? &*result.water : nullptr;
    REQUIRE(water);
    REQUIRE(water->media.size() == 1);
    CHECK(water->media.front().key == "fresh");
    REQUIRE(water->bodies.size() == 1);
    CHECK(water->bodies.front().surface_y == 9);
    REQUIRE(water->corners.size() == 1);
    const auto& corners = water->corners.front().points;
    REQUIRE(corners.size() == 6);
    const auto axes = [](const exact_point& point) {
        return std::array{point.x.to_single(), point.y.to_single(), point.z.to_single()};
    };
    CHECK(axes(corners[0]) == std::array{4.F, 9.F, 6.F});
    CHECK(axes(corners[1]) == std::array{6.F, 9.F, 6.F});
    CHECK(axes(corners[2]) == std::array{6.F, 9.F, 2.F});
    CHECK(axes(corners[3]) == std::array{4.F, 9.F, 2.F});
    CHECK(axes(corners[4]) == std::array{4.5F, 9.F, 5.5F});
    CHECK(axes(corners[5]) == std::array{5.5F, 9.F, 5.5F});
    REQUIRE(result.lights.size() == 4);
    CHECK(result.lights[0].value.id == "unframed");
    CHECK(axes(result.lights[0].point) == std::array{1.F, 2.F, 3.F});
    CHECK(result.lights[1].value.id == "owner");
    CHECK(axes(result.lights[1].point) == std::array{5.F, 12.F, 15.F});
    CHECK(result.lights[2].value.id == "explicit");
    CHECK(axes(result.lights[2].point) == std::array{1.5F, 3.F, 4.5F});
    CHECK(result.lights[2].value.radius == 1);
    CHECK(result.lights[3].value.id == "child");
    CHECK(result.lights[3].value.radius == 6);
}

TEST_CASE("effective roofs keep live transfers and validate in copied intent order" *
          doctest::test_suite("map_effective_annotations")) {
    const prefab_reference live{"World", "Placement", "live"};
    const prefab_reference retired{"World", "Placement", "retired"};
    const prefab_reference removed{"World", "Placement", "removed"};
    const std::array inventory{retired, live, live, removed};
    prefab_instance removed_owner{};
    removed_owner.removed = true;
    removed_owner.bindings.entries.push_back({{"Placement", "roof"}, removed.id, {}, false});
    const std::array instances{std::move(removed_owner)};
    const std::array transfers{prefab_binding_transfer{"source", {{"Placement", "roof"}, "retired", {}, false}, true},
                               prefab_binding_transfer{"source", {{"Placement", "roof"}, "live", {}, false}, true}};
    const std::array active{std::string_view("live")};
    const std::array links{prefab_roof_link{"z", live, {}, {}, 1},
                           prefab_roof_link{"a", live, {{"Local", "Placement", "missing"}}, {}, 2}};
    const std::array poses{standalone_transform{"RoofLink", "a", {0, 7, 0, 0, 2}, {}}};
    const auto value = build_effective_roof_intent(
        {inventory, links, {}, effective_authored_instances(std::span(instances)), transfers, active, {}, poses});
    REQUIRE(std::holds_alternative<effective_roof_intent>(value));
    const auto& intent = std::get<effective_roof_intent>(value);
    REQUIRE(intent.roofs.size() == 1);
    CHECK(intent.roofs[0].id == "live");
    REQUIRE(intent.links.size() == 2);
    CHECK(intent.links[0].id == "a");
    CHECK(intent.links[0].above_y == 11);
    const std::array markers{marker("m1", "same"), marker("m2", "same")};
    const auto duplicate = validate_effective_annotations(intent.view(), {}, markers, active, {});
    REQUIRE(std::holds_alternative<refusal>(duplicate));
    CHECK(std::get<refusal>(duplicate).reason == refusal_reason::identity_duplicate);
    CHECK(std::get<refusal>(duplicate).entity_id().view() == "same");
    CHECK(std::get<refusal>(duplicate).subject_kind().view() == "effective marker name");
    CHECK(std::get<refusal>(duplicate).index() == 1);
    const auto invalid = validate_effective_annotations(intent.view(), {}, {}, active, {});
    REQUIRE(std::holds_alternative<refusal>(invalid));
    const auto& error = std::get<refusal>(invalid);
    CHECK(error.reason == refusal_reason::authored_value_mismatch);
    CHECK(error.entity_id().view() == "missing");
    CHECK(error.expected_child_kind().view() == "Record");
    CHECK(error.expected_reference_scope() == 1);
}

TEST_CASE("marker capture retains selected order and skips retired origins" *
          doctest::test_suite("map_effective_annotations")) {
    const std::array world{marker("z", "shared"), marker("a", "other")};
    const std::array transfers{prefab_binding_transfer{"source", {{"Marker", "local"}, "z", {}, false}, false},
                               prefab_binding_transfer{"second", {{"Marker", "local"}, "z", {}, false}, false},
                               prefab_binding_transfer{"retired", {{"Marker", "local"}, "a", {}, false}, true}};
    const auto local = marker("a", "shared");
    const prefab_child payload{{"Marker", "a"}, local, {{0, 0, 0}, 0, 1}, {}, "Marker"};
    const std::array children{child(local, payload, "Marker")};
    const std::array poses{standalone_transform{"Marker", "z", {9, 0, 0, 0, 1}, {}}};
    const auto capture = capture_effective_markers(world, poses, transfers, children);
    REQUIRE(std::holds_alternative<std::vector<effective_marker_candidate>>(capture));
    const auto& rows = std::get<std::vector<effective_marker_candidate>>(capture);
    REQUIRE(rows.size() == 3);
    CHECK(rows[0].value->id == "z");
    REQUIRE(rows[0].instance);
    CHECK(rows[0].instance.value_or("") == "source");
    REQUIRE(rows[0].frame);
    CHECK(rows[0].frame.value_or(effective_transform{}).x == 9);
    CHECK_FALSE(rows[1].frame);
    CHECK_FALSE(rows[1].instance);
    REQUIRE(rows[2].instance);
    CHECK(rows[2].instance.value_or("") == "building");
}
