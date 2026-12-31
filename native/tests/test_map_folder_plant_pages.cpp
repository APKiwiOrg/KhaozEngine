#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/folder_pages.hpp"
#include "worlddata/map/folder_plant_links.hpp"
#include "worlddata/map/scene_generation.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstdint>
#include <memory>
#include <ostream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

enum class roof_case : std::uint8_t { same, crossing, removed, two };

std::string roof_map(roof_case scenario) {
    auto text = canonical_line(read_bytes("fixtures/map/placement-cell-roof-union.json"));
    if (scenario == roof_case::same)
        return text;
    const auto prefabs = value_of(text, "prefabs");
    const auto instances = value_of(prefabs, "instances");
    const auto children = canonical_items(instances);
    REQUIRE(children.size() == 1);
    const auto original = children.front();
    auto crossing = changed(std::string(original), {R"("position":{"x":32)", R"("position":{"x":96)"});
    if (scenario == roof_case::removed)
        crossing.insert(crossing.size() - 1, R"(,"removed":true)");
    std::string rows = "[" + crossing;
    if (scenario == roof_case::two) {
        auto second = changed(crossing, {R"("id":"outlying")", R"("id":"opposite")"});
        second = changed(std::move(second), {R"("position":{"x":96)", R"("position":{"x":-96)"});
        second = changed(std::move(second), {R"("worldId":"outlying/leaf")", R"("worldId":"opposite/leaf")"});
        second = changed(std::move(second), {R"("numericId":"3")", R"("numericId":"4")"});
        rows.append(",").append(second);
    }
    rows.push_back(']');
    const std::string original_rows(instances);
    text = changed(std::move(text), {original_rows, rows});
    if (scenario == roof_case::two)
        text = changed(std::move(text), {R"("numericIdHighWaterMark":"3")", R"("numericIdHighWaterMark":"4")"});
    return text;
}

reach_page roof_reach(roof_case scenario) {
    const auto text = roof_map(scenario);
    const auto opened = open_map::from_memory(text);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    auto lease = map.lease();
    auto verification = verify_assets(map_prefab_inventory_trace::placement_union_graph(*lease.picture().root));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verification));
    folder_budget budget;
    auto result =
        convert_folder(map, std::get<std::shared_ptr<const verified_assets>>(std::move(verification)), budget);
    if (const auto* failure = std::get_if<convert_failure>(&result)) {
        CAPTURE(failure->name());
        CAPTURE(failure->kind.view());
        CAPTURE(failure->target.value_or(check_target{}).kind.view());
        CAPTURE(failure->target.value_or(check_target{}).name.view());
        CAPTURE(static_cast<int>(failure->fault));
        FAIL("the directed roof map did not convert");
    }
    const auto& files = std::get<converted_folder>(result).files;
    constexpr folder_file reach{folder_kind::reach, {0, 0}};
    const auto found = std::ranges::find(files, reach, &written_file::name);
    REQUIRE(found != files.end());
    const std::string map_id = std::string(value_of(text, "id"));
    return read_reach_page(folder_bytes_of(found->text), reach.place, map_id, budget);
}

} // namespace

TEST_SUITE_BEGIN("map_folder_plant_pages");

TEST_CASE("standing foreign buildings each name their external roof placement") {
    for (const auto scenario : {roof_case::same, roof_case::crossing, roof_case::removed, roof_case::two}) {
        CAPTURE(static_cast<int>(scenario));
        const auto page = roof_reach(scenario);
        std::vector<std::string_view> buildings;
        for (const auto& row : page.backs_of({0, 0})) {
            if (row.source_kind != thing_kind::instance)
                continue;
            CHECK(row.target_kind == thing_kind::placement);
            CHECK(row.target_id == R"("door")");
            buildings.push_back(row.source_id);
            if (row.source_id == R"("opposite")")
                CHECK(row.source_square == square_place{-2, 0});
            else
                CHECK(row.source_square == square_place{1, 0});
        }
        if (scenario == roof_case::crossing)
            CHECK(buildings == std::vector<std::string_view>{R"("outlying")"});
        else if (scenario == roof_case::two)
            CHECK(buildings == std::vector<std::string_view>{R"("opposite")", R"("outlying")"});
        else
            CHECK(buildings.empty());
    }
}

namespace {

struct child_change {
    std::string_view instance_id;
    std::string_view key;
    std::string_view payload;
};

std::string replace_child(std::string map, const child_change& replacement) {
    const auto instances = canonical_items(value_of(value_of(map, "prefabs"), "instances"));
    const auto found = std::ranges::find_if(instances, [&](std::string_view row) {
        return canonical_inside(value_of(row, "id")) == replacement.instance_id;
    });
    REQUIRE(found != instances.end());
    const auto original = std::string(*found);
    const auto overrides = value_of(original, "overrides");
    auto list = std::string(overrides.substr(0, overrides.size() - 1));
    if (overrides != "[]")
        list.push_back(',');
    list.append(R"({"type":"Replace","child":)")
        .append(replacement.key)
        .append(R"(,"value":)")
        .append(replacement.payload)
        .append("}]");
    const auto replaced = changed(original, {overrides, list});
    return changed(std::move(map), {original, replaced});
}

std::string yard_external(bool light) {
    auto map = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
    const auto asset = light ? "tower" : "hut";
    const auto definition = canonical_line(read_bytes(std::string("fixtures/map/maps/yard/assets/") + asset));
    const std::string_view key = light ? R"({"kind":"Light","key":"lamp"})" : R"({"kind":"Surface","key":"paint"})";
    const auto children = canonical_items(value_of(definition, "children"));
    const auto found = std::ranges::find(children, key, [](std::string_view row) { return value_of(row, "key"); });
    REQUIRE(found != children.end());
    std::string child(*found);
    if (light) {
        const auto previous = std::string(value_of(value_of(child, "value"), "owner"));
        child = changed(std::move(child), {previous, R"({"scope":"World","kind":"Placement","id":"post"})"});
    } else {
        child =
            changed(std::move(child), {R"("paintTargetSurfaceId":"exterior")", R"("paintTargetSurfaceId":"ledge")"});
        child = changed(std::move(child), {R"("kind":"Surface","id":"exterior")", R"("kind":"Surface","id":"ledge")"});
    }
    return replace_child(std::move(map), {light ? "tower" : "a", key, child});
}

std::string rooms_group() {
    auto map = canonical_line(read_bytes("fixtures/map/maps/rooms/whole.json"));
    map.insert(
        map.size() - 1,
        R"(,"buildingIntent":{"payloadVersion":1,"roofLinks":[],"roofGroups":[{"id":"shared","rooms":[{"scope":"World","kind":"Record","id":"east/lower"},{"scope":"World","kind":"Record","id":"west/lower"}]}],"lights":[],"markers":[]})");
    return map;
}

struct directed_edge {
    thing_kind source_kind;
    std::string_view source_id;
    thing_kind target_kind;
    std::string_view target_id;
    square_place square;
    std::string_view owner;
    std::string_view reverse_owner;
};

reach_page legacy_reach(const std::string& input, std::string_view fixture, const directed_edge& wanted) {
    const auto opened = open_map::from_memory(input);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto models = models_of(fixture);
    const auto legacy = scene_generation::capture(map, models);
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(legacy));
    const auto& metadata = std::get<std::shared_ptr<const scene_generation>>(legacy)->contents();
    if (!wanted.owner.empty()) {
        const auto found = metadata.owners.find(wanted.owner);
        REQUIRE(found != metadata.owners.end());
        CHECK(std::ranges::find(found->second.owner_edges, wanted.reverse_owner) != found->second.owner_edges.end());
    } else {
        const auto found = metadata.rows.find({"Surface", "ledge"});
        CHECK((found == metadata.rows.end() || !found->second.owner.has_value()));
    }

    folder_budget budget;
    const auto result = convert_folder(map, models, budget);
    REQUIRE(std::holds_alternative<converted_folder>(result));
    const auto& files = std::get<converted_folder>(result).files;
    const folder_file reach{folder_kind::reach, region_of(wanted.square)};
    const auto found = std::ranges::find(files, reach, &written_file::name);
    REQUIRE(found != files.end());
    return read_reach_page(folder_bytes_of(found->text), reach.place, value_of(input, "id"), budget);
}

void check_legacy(const std::string& input, std::string_view fixture, const directed_edge& edge) {
    const auto page = legacy_reach(input, fixture, edge);
    const auto rows = page.backs_of(edge.square);
    const auto found = std::ranges::find_if(rows, [&](const back_entry& row) {
        return row.source_kind == edge.source_kind && row.source_id == edge.source_id &&
               row.target_kind == edge.target_kind && row.target_id == edge.target_id;
    });
    CHECK((found != rows.end()) == !edge.owner.empty());
}

} // namespace

TEST_CASE("cross-square reverse links agree with legacy scene ownership") {
    check_legacy(rooms_group(), "rooms",
                 {thing_kind::roof_group,
                  R"("shared")",
                  thing_kind::record,
                  R"("west/lower")",
                  {-1, 0},
                  "Prefab:west",
                  "RoofGroup:shared"});
    check_legacy(yard_external(true), "yard",
                 {thing_kind::light,
                  R"("tower/lamp")",
                  thing_kind::placement,
                  R"("post")",
                  {-1, -1},
                  "Placement:post",
                  "Prefab:tower"});
    check_legacy(yard_external(false), "yard",
                 {thing_kind::surface, R"("a/paint")", thing_kind::surface, R"("ledge")", {-1, -1}, {}, {}});
}

TEST_CASE("the owners of one square share the limit of rule checks, and other squares do not count") {
    const khaoz::fp::FpScope scope;
    folder_budget budget;
    folder_plant_links links(scope, budget, 4);
    for (const std::string_view id : {"first", "second"})
        links.add_rule({1, 0}, {id, "tree", {}, foliage::clearance_kind::solid, {-1, -1, 1, 1}});
    prefab_placement tree;
    tree.asset_id = "tree";
    constexpr effective_transform still{0, 0, 0, 0, 1};
    constexpr square_place full{0, 0}, other{1, 0};
    links.add_owner(thing_kind::placement, "a", full, still, &tree);
    links.add_owner(thing_kind::placement, "b", other, still, &tree);
    links.add_owner(thing_kind::placement, "c", full, still, &tree);
    const auto largest = links.largest_rule_work().value_or(plant_rule_work{});
    CHECK(largest.square == full);
    CHECK(largest.count == 4);
    try {
        links.add_owner(thing_kind::placement, "d", full, still, &tree);
        FAIL_CHECK("the limit let one more check through");
    } catch (const plant_rule_work_exceeded& refused) {
        CHECK(refused.work.square == full);
        CHECK(refused.work.count == 5);
        CHECK(refused.work.limit == 4);
    }
}

TEST_CASE("a rectangle over the end of the world names no square outside of it") {
    constexpr double end = 2'097'152;
    const auto high = plant_squares({end - 1, end - 65, end + 1000, end + 1000});
    CHECK(high.first == square_place{32767, 32766});
    CHECK(high.last == square_place{32767, 32767});
    CHECK(high.count() == 2);
    const auto low = plant_squares({-end - 1000, -end - 1000, -end + 1, -end + 65});
    CHECK(low.first == square_place{-32768, -32768});
    CHECK(low.last == square_place{-32768, -32767});
    CHECK(low.count() == 2);
}

TEST_SUITE_END();
