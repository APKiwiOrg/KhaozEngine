#include "map_window_comparison.hpp"

#include "worlddata/common/sha256.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <filesystem>
#include <map>
#include <memory>
#include <span>
#include <string>
#include <string_view>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

/// The public map with a building that has no storey and whose own wall reaches far out to the east.
std::string wing_map() { return canonical_line(read_bytes("fixtures/map/maps/wing/whole.json")); }

/// The same building without its wall and its lamp, so that each thing in it has a small box of its own.
std::string canopy_map() {
    auto text = wing_map();
    for (const std::string_view row : {R"({"child":)", R"({"type":"Add","child":)"}) {
        const auto first = text.find(std::string(row).append(R"({"kind":"Record","key":"high"})"));
        const auto last = text.find(std::string(row).append(R"({"kind":"Surface","key":"sill"})"));
        REQUIRE((first < last && last != std::string::npos));
        text.erase(first, last - first);
    }
    text = changed(text, {R"("worldId":"prefab/wing/Light/lamp","numericId":null,"removed":false)",
                          R"("worldId":"prefab/wing/Light/lamp","numericId":null,"removed":true)"});
    return changed(text,
                   {R"("overrides":[)", R"("overrides":[{"type":"Remove","child":{"kind":"Light","key":"lamp"}},)"});
}

struct new_child {
    std::string_view kind;
    std::string_view id;
    std::string_view value;
    std::string_view references = {};
    /// What stands before the value and after it.
    std::string_view member = "value";
    std::string_view anchor = {};
};

/// The same map with one more child in its building.
std::string with_child(std::string text, const new_child& add) {
    const auto key = std::string(R"({"kind":")").append(add.kind).append(R"(","key":")").append(add.id).append("\"}");
    constexpr std::string_view bound = R"({"child":{"kind":"Surface","key":"sill"},"worldId")";
    constexpr std::string_view added = R"({"type":"Add","child":{"kind":"Surface","key":"sill"})";
    std::string binding(R"({"child":)"), child(R"({"type":"Add","child":)");
    binding.append(key).append(R"(,"worldId":"prefab/wing/)").append(add.kind).append("/").append(add.id);
    binding.append(R"(","numericId":null,"removed":false},)").append(bound);
    child.append(key).append(R"(,"value":{"type":")").append(add.kind).append(R"(","key":)").append(key);
    child.append(",\"").append(add.member).append("\":").append(add.value).append(add.anchor);
    child.append(R"(,"localTransform":{"position":{"x":0,"y":0,"z":0},"yawRadians":0,"scale":1},"references":[)");
    child.append(add.references).append("]}},").append(added);
    return changed(changed(std::move(text), {bound, binding}), {added, child});
}

std::string with_group(std::string text) {
    return with_child(std::move(text), {.kind = "RoofGroup", .id = "crown", .value = R"({"id":"crown","rooms":[]})"});
}

/// A reference to an object of the map, or of the building that names it.
struct roof_name {
    std::string_view scope;
    std::string_view id;
};

std::string with_link(std::string text, const roof_name& roof, std::string_view groups = {}) {
    std::string value(R"({"id":"top","roof":{"scope":")");
    value.append(roof.scope).append(R"(","kind":"Placement","id":")").append(roof.id);
    value.append(R"("},"rooms":[],"groups":[)").append(groups).append(R"(],"aboveY":4})");
    return with_child(std::move(text), {.kind = "RoofLink", .id = "top", .value = value});
}

/// The same map with objects that are roofs, and with storeys.
std::string with_intent(std::string text, const roof_name& roof, std::string_view storeys = {}) {
    std::string intent(R"("buildingIntent":{"payloadVersion":1,"roofLinks":[],"roofGroups":[],"lights":[],)");
    intent.append(R"("markers":[],"roofs":[)");
    if (!roof.id.empty())
        intent.append(R"({"scope":")")
            .append(roof.scope)
            .append(R"(","kind":"Placement","id":")")
            .append(roof.id)
            .append("\"}");
    intent.append(R"(],"storeys":[)").append(storeys).append(R"(]},"supportRecipe":)");
    return changed(std::move(text), {R"("supportRecipe":)", intent});
}

struct lines_elsewhere {
    /// What stands before "high" and "low" in their names.
    std::string_view before_name;
    std::string_view floor;
};

/// The text of a building whose wall stands on lines elsewhere. Its own two lines end near it.
std::string on_lines(std::string text, const lines_elsewhere& lines) {
    const auto& [before_name, floor] = lines;
    for (const auto& [line, member] : {std::array<std::string_view, 2>{"high", "upperChain"},
                                       std::array<std::string_view, 2>{"low", "lowerChain"}}) {
        const auto far = std::string(before_name).append(line);
        const auto chain = [&](std::string_view id, std::string_view on) {
            std::string named("\"");
            return named.append(member)
                .append(R"(":{"id":")")
                .append(id)
                .append(R"(","anchor":{"surfaceId":")")
                .append(on);
        };
        const auto target = [&](std::string_view end, std::string_view scope, std::string_view kind,
                                std::string_view id) {
            std::string row(R"("path":"/value/)");
            row.append(member).append(end).append(R"(","target":{"scope":")").append(scope);
            return row.append(R"(","kind":")").append(kind).append(R"(","id":")").append(id).append("\"");
        };
        text = changed(text, {chain(line, "sill"), chain(far, floor)});
        text = changed(text, {target("/anchor/surfaceId", "Local", "Surface", "sill"),
                              target("/anchor/surfaceId", "World", "Surface", floor)});
        text = changed(text, {target("/id", "Local", "Record", line), target("/id", "World", "Record", far)});
        text = changed(text, {R"("ground","address":{"x":"18")", R"("ground","address":{"x":"3")"});
    }
    return text;
}

/// The public map with a floor of its building that has no cells and paints a piece of ground in this column.
std::string painting_map(int column) {
    auto text = wing_map();
    const std::string floors(value_of(text, "surfaces")), ground(value_of(text, "surfacePatches"));
    const auto plaza = changed(std::string(canonical_items(floors).front()), {R"("id":"ground")", R"("id":"plaza")"});
    text = changed(text, {floors, floors.substr(0, floors.size() - 1) + "," + plaza + "]"});
    text = changed(text, {ground, ground.substr(0, ground.size() - 1) +
                                      R"(,{"key":{"surfaceId":"plaza","slotX":"0","slotZ":"0"},"cellMinX":)" +
                                      std::to_string(column) +
                                      R"(,"cellMinZ":2,"width":1,"depth":1,"heights":"AAAAAAAAAAAAAAAAAAAAAA==",)"
                                      R"("cells":"AAAAAAAAAAA=","presence":"AQAAAAAAAAA=",)"
                                      R"("cornerDependencies":[],"edgeSubdivisions":[],"records":[]}])"});
    return with_child(
        text,
        {.kind = "Surface",
         .id = "cover",
         .value = R"({"id":"cover","frame":{"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":)"
                  R"({"numerator":1,"denominator":100},"rowDirection":"NegativeZ","datum":"WorldY0"},)"
                  R"("role":"PaintOverride","presencePolicy":"Native","paintTargetSurfaceId":"plaza",)"
                  R"("indoorSpan":null,"semanticSha256":)"
                  R"("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"})",
         .references =
             R"({"path":"/surface/paintTargetSurfaceId","target":{"scope":"World","kind":"Surface","id":"plaza"}})",
         .member = "surface",
         .anchor = R"(,"patches":[])"});
}

/// Whether a window takes the building.
bool takes_wing(window_comparison& windows, const ground_box& box, scene_channels channels) {
    return windows.choice(box, channels).find("owner Prefab:wing\n") != std::string::npos;
}

/// A window at the eastern end of the building, where only its wall is.
ground_box far_end(const window_comparison& windows) {
    const auto box = windows.nine().boxes().find("wing")->second;
    return {box.max_x - 0.5, box.min_z, box.max_x + 1, box.max_z};
}

} // namespace

TEST_SUITE_BEGIN("map_folder_owners");

TEST_CASE("a window of a map folder takes the same buildings and objects as one of format 9") {
    tally all;
    for (const auto& name : public_maps()) {
        CAPTURE(name);
        const both_formats map(name);
        tally counts;
        compare_map(map, counts);
        all.add(counts);
        MESSAGE(name << ": " << counts.windows << " windows, " << counts.with_buildings << " with a building, "
                     << counts.products << " products, format 9 otherwise in "
                     << counts.otherwise[box_cause::hanging_light] << " by a light, "
                     << counts.otherwise[box_cause::far_points] << " by far points, "
                     << counts.otherwise[box_cause::no_box] << " without any box, "
                     << counts.otherwise[box_cause::lone_group] << " by a lone group, "
                     << counts.otherwise[box_cause::floor_without_cells] << " by a floor without cells, "
                     << counts.by_place << " with a patch more because of a moved floor, " << counts.for_lines
                     << " patches that only format 9 reads for the line of a wall, " << counts.read_along
                     << " that another search of the folder reads, " << counts.met_there
                     << " that the search around a moved floor meets, " << counts.over_no_ground
                     << " records over no ground, and " << counts.held_text());
    }
    all.require_every_kind();
    CHECK(all.unseen_walls == 0);
    CHECK(all.passed_walls == 0);
    CHECK(all.read_along == 0);
    CHECK(all.met_there == 0);
    CHECK(all.over_no_ground == 0);
    CHECK(all.otherwise[box_cause::hanging_light] > 0);
    CHECK(all.otherwise[box_cause::far_points] > 0);
    CHECK(all.otherwise[box_cause::no_box] > 0);
}

TEST_CASE("a map folder ends each thing where format 9 ends it") {
    for (const auto& name : public_maps()) {
        CAPTURE(name);
        const both_formats map(name);
        tally counts;
        window_comparison windows(map, counts);
        compare_ends(map, windows);
    }
}

TEST_CASE("a window of a map folder never says that it holds the whole world") {
    // The map has no plants, so a window can ask for everything.
    const both_formats map("wing");
    tally counts;
    window_comparison windows(map, counts);
    const ground_box everything{-500, -500, 500, 500};
    const auto scope = scope_of(everything, scene_channels::all);
    REQUIRE(static_cast<int>(acquire_scene(*map.map, map.nine, scope, {}).status) ==
            static_cast<int>(scoped_scene_status::whole_world_complete));
    CHECK(static_cast<int>(acquire_scene(scene_manifest{}, map.ten(), scope, {}).status) ==
          static_cast<int>(scoped_scene_status::complete_for_scope));
    windows.product(everything, scene_channels::all);
    CHECK(counts.products == 1);
}

TEST_CASE("a building and an object that end on a border are found behind it") {
    const auto yard = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
    const auto models = models_of("yard");
    const auto map_with = [&](bool building, double x, int scale, const map_trace::scratch_folder& place) {
        const auto text =
            building ? changed(yard, {R"("position":{"x":24.25,"y":0.25,"z":-3.125},"yawRadians":0.371,"scale":1.2)",
                                      R"("position":{"x":)" + json_number(x) +
                                          R"(,"y":0.25,"z":-32},"yawRadians":0,"scale":)" + std::to_string(scale)})
                     : with_rows(yard, {"placements", R"({"id":"edge","kind":"item","x":)" + json_number(x) +
                                                          R"(,"z":-32,"y":0,"yaw":0,"scale":)" + std::to_string(scale) +
                                                          R"(,"tags":[],"assetId":"deck"})"});
        return both_formats(text, place.path, models);
    };
    for (const bool building : {true, false})
        // The large one stands so far from its end that only its row leads from there to its home.
        for (const int scale : {1, 32}) {
            CAPTURE(building);
            CAPTURE(scale);
            const std::string name(building ? "tower" : "edge");
            tally counts;
            const map_trace::scratch_folder first, second;
            const auto at_zero = map_with(building, 0, scale, first);
            // A box that ends on a whole centimetre has one more in its row.
            const auto end = window_comparison(at_zero, counts).nine().boxes().find(name)->second.max_x - 0.01;
            const auto border = square_metres * std::ceil((end + (scale == 1 ? 0 : 2 * square_metres)) / square_metres);
            const auto map = map_with(building, border - end, scale, second);
            window_comparison windows(map, counts);
            const auto box = windows.nine().boxes().find(name)->second;
            REQUIRE(box.max_x == doctest::Approx(border + 0.01));
            const auto home = std::floor((border - end) / square_metres), behind = border / square_metres;
            REQUIRE((scale == 1 ? home == behind - 1 : home < behind - 1));
            for (const double steps : {0.0, 0.5, 2.0, 4.0, 64.0}) {
                CAPTURE(steps);
                const auto from = border + steps / pose_quantum;
                const auto taken = windows.choice({from, -34, from + 10, -30}, scene_channels::all);
                CHECK((steps != 0 ||
                       taken.find(building ? "owner Prefab:tower\n" : "owner Placement:edge\n") != std::string::npos));
            }
        }
}

TEST_CASE("the wall of a building is found at its outer face and at its top") {
    // The building is turned and scaled, and nothing else in it reaches as far as this wall.
    const map_trace::scratch_folder place;
    const both_formats map(canonical_line(read_bytes("fixtures/map/maps/wing/whole.json")), place.path,
                           models_of("wing"));
    tally counts;
    window_comparison windows(map, counts);
    const auto box = windows.nine().boxes().find("wing")->second;
    const auto& rows = windows.nine().rows();
    const auto wall = std::ranges::find_if(rows, [&](const auto& row) {
        return row.first.kind == "Record" && windows.nine().changed().contains(row.first);
    });
    REQUIRE(wall != rows.end());
    const auto needed = "needs Record " + std::string(wall->first.id) + "\n";
    const auto middle = (box.min_z + box.max_z) / 2;
    CHECK(windows.choice({box.max_x - 0.005, middle - 1, box.max_x + 5, middle + 1}, scene_channels::rooms)
              .find(needed) != std::string::npos);
    CHECK(windows.choice({box.max_x + 0.005, middle - 1, box.max_x + 5, middle + 1}, scene_channels::rooms)
              .find(needed) == std::string::npos);
    // A window over the top of everything finds it like one at its foot.
    auto above = scope_of({box.max_x - 0.005, middle - 1, box.max_x + 5, middle + 1}, scene_channels::rooms);
    above.draw.min_y = 1000;
    above.draw.max_y = 1001;
    const auto ten = discover_scene(scene_manifest{}, map.ten(), above);
    CHECK(choice_of(ten).find(needed) != std::string::npos);
}

TEST_CASE("a roof group has the box of its building only when nothing brings it in") {
    const auto models = models_of("wing");
    // No link, a link that names the group, and a link whose roof has the name of the group.
    std::array<std::size_t, 3> places{};
    for (std::size_t link = 0; link < places.size(); ++link) {
        CAPTURE(link);
        auto text = with_group(canopy_map());
        if (link != 0)
            text = with_intent(with_link(text, {"Local", "item"},
                                         link == 1 ? R"({"scope":"Local","kind":"RoofGroup","id":"crown"})" : ""),
                               {"World", "prefab/wing/Placement/item"});
        if (link == 2)
            text = changed(text, {"prefab/wing/RoofGroup/crown", "prefab/wing/Placement/item"});
        const map_trace::scratch_folder place;
        const both_formats map(text, place.path, models);
        tally counts;
        compare_map(map, counts, 11);
        window_comparison windows(map, counts);
        const auto box = windows.nine().boxes().find("wing")->second;
        for (int column = 0; box.min_x + column < box.max_x; ++column)
            for (int line = 0; box.min_z + line < box.max_z; ++line) {
                const auto x = box.min_x + column, z = box.min_z + line;
                if (takes_wing(windows, {x, z, x + 0.01, z + 0.01}, scene_channels::annotations))
                    ++places.at(link);
            }
    }
    // The link that names it stands at its roof, which is a small one here, and between the things of the building
    // there is nothing.
    CHECK(places[1] > 0);
    CHECK(places[1] < places[0]);
    CHECK(places[2] == places[0]);
}

TEST_CASE("the roof of a building can be an object of the map in another square") {
    const auto text = with_rows(wing_map(), {"placements", R"({"id":"shed","kind":"roof","x":-50,"z":40,"y":3,)"
                                                           R"("yaw":0,"scale":1,"tags":[],"assetId":"roof"})"});
    const auto models = models_of("wing");
    const map_trace::scratch_folder place;
    const both_formats map(with_intent(with_link(text, {"World", "shed"}), {"World", "shed"}), place.path, models);
    tally counts;
    compare_map(map, counts, 11);
    window_comparison windows(map, counts);
    const ground_box shed{-51, 39, -49, 41};
    CHECK(takes_wing(windows, shed, scene_channels::annotations));

    // The building is damaged now. Only a window at its roof needs it, and none beside the roof in the same square.
    const auto status_of = [&](const ground_box& box) {
        return static_cast<int>(
            acquire_scene(scene_manifest{}, map.ten(), scope_of(box, scene_channels::all), {}).status);
    };
    constexpr ground_box beside{-20, 10, -19, 11};
    CHECK(status_of(beside) == static_cast<int>(scoped_scene_status::complete_for_scope));
    std::ofstream(place.path / "pieces" / "s_0_-1.things.jsonl", std::ios::binary | std::ios::trunc) << "x";
    CHECK(status_of(shed) == static_cast<int>(scoped_scene_status::corrupt));
    CHECK(status_of(beside) == static_cast<int>(scoped_scene_status::complete_for_scope));
}

TEST_CASE("the model of a building can name a roof outside or a roof that nobody has") {
    const auto own_file = [](std::string_view file) {
        return read_bytes(std::filesystem::path("fixtures/map/maps/yard/assets") / file);
    };
    const auto digest = [](std::string_view text) {
        return hex_text(khaoz::worlddata::sha256(std::as_bytes(std::span(text))));
    };
    for (const std::string_view roof : {"post", "nobody", "wrong scope"}) {
        CAPTURE(roof);
        const auto old_tower = own_file("tower"), old_manifest = own_file("manifest");
        const auto tower = changed(
            old_tower,
            {R"("roofs":[)",
             std::string(R"("roofs":[{"scope":"World","kind":"Placement","id":")").append(roof).append(R"("},)")});
        const auto manifest = changed(old_manifest, {digest(old_tower), digest(tower)});
        auto text = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
        text = changed(changed(text, {digest(old_tower), digest(tower)}), {digest(old_manifest), digest(manifest)});
        // A roof of the map has to say that it means the map.
        if (roof == "wrong scope")
            text = with_rows(text, {"roofs", R"({"scope":"Local","kind":"Placement","id":"post"})"});

        const auto opened = open_map::from_memory(text);
        REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
        const auto graph = map_prefab_inventory_trace::document_graph(
            *std::get<std::unique_ptr<open_map>>(opened)->lease().picture().root, [&](const asset_reference& file) {
                const auto name = std::filesystem::path(file.path).filename().string();
                return name == "tower" ? tower : name == "manifest" ? manifest : own_file(name);
            });
        const auto models = verify_assets(graph);
        REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(models));
        const map_trace::scratch_folder place;
        const both_formats map(text, place.path, std::get<std::shared_ptr<const verified_assets>>(models));

        // The object stands in another square than the building, and it is a roof without its building too.
        const auto box = roof == "nobody" ? ground_box{20, -8, 28, 0} : ground_box{-3, -3, -1, -1};
        const auto scope = scope_of(box, scene_channels::placements);
        const auto nine = acquire_scene(*map.map, map.nine, scope, {}),
                   ten = acquire_scene(scene_manifest{}, map.ten(), scope, {});
        CHECK(static_cast<int>(ten.status) == static_cast<int>(nine.status));
        if (roof != "post") {
            // Both formats refuse the scene.
            REQUIRE((nine.detail && ten.detail));
            CHECK(static_cast<int>(filled(ten.detail).reason) == static_cast<int>(filled(nine.detail).reason));
            continue;
        }
        REQUIRE((nine.scene && ten.scene));
        CHECK(ten.scene->product().annotation_digest() == nine.scene->product().annotation_digest());
        CHECK_FALSE(nine.scene->product().annotation_digest().empty());
    }
}

TEST_CASE("a building and the ground can name one storey of the map") {
    constexpr std::string_view sill = R"(,"anchor":{"surfaceId":"sill","slotX":"0","slotZ":"0"})";
    constexpr std::string_view outside =
        R"("parent":{"id":"outside","anchor":{"surfaceId":"ground","slotX":"0","slotZ":"0"}})";
    const auto room = [&](std::string_view id) {
        std::string row(R"({"type":"space","id":")");
        return row.append(id)
            .append(R"(","kind":2,)")
            .append(outside)
            .append(R"(,"aliasOf":null,"domainTags":[],"walls":[],"portals":[],"links":[]})");
    };
    const auto shape = [&](std::string_view space, std::string_view floor, std::string_view corner) {
        std::string row(R"({"type":"prism","id":")");
        row.append(space).append(R"(-domain","payloadVersion":1,"space":{"id":")").append(space);
        row.append(R"(","anchor":{"surfaceId":")").append(floor).append(R"(","slotX":"0","slotZ":"0"}},)");
        row.append(outside).append(R"(,"instanceId":"","storeyId":"attic","footprint":{"frame":)");
        row.append(R"({"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,)");
        row.append(R"("denominator":100},"rowDirection":"NegativeZ","datum":"WorldY0"},"rects":[{"minX":)");
        return row.append(corner).append(R"(}],"rings":[]},"lowerY":0,"upperY":3})");
    };
    const auto leads = [](std::string_view path, std::string_view scope, std::string_view kind, std::string_view id) {
        std::string row(R"({"path":")");
        row.append(path).append(R"(","target":{"scope":")").append(scope).append(R"(","kind":")").append(kind);
        return row.append(R"(","id":")").append(id).append("\"}}");
    };
    const auto parents = leads("/anchor/surfaceId", "Local", "Surface", "sill") + "," +
                         leads("/value/parent/anchor/surfaceId", "World", "Surface", "ground") + "," +
                         leads("/value/parent/id", "World", "Record", "outside");
    const auto names = parents + "," + leads("/value/space/anchor/surfaceId", "Local", "Surface", "sill") + "," +
                       leads("/value/space/id", "Local", "Record", "zone") + "," +
                       leads("/value/storeyId", "World", "Storey", "attic");
    const auto zone = room("zone"), zone_shape = shape("zone", "sill", R"("0","minZ":"0","maxX":"2","maxZ":"2")");
    auto text =
        with_child(with_child(changed(wing_map(), {R"("bindings":{"entries":[)",
                                                   R"("parentSpace":{"id":"outside","anchor":{"surfaceId":"ground",)"
                                                   R"("slotX":"0","slotZ":"0"}},"bindings":{"entries":[)"}),
                              {.kind = "Record", .id = "zone", .value = zone, .references = parents, .anchor = sill}),
                   {.kind = "Record", .id = "zone-domain", .value = zone_shape, .references = names, .anchor = sill});
    text = with_intent(text, {}, R"({"payloadVersion":1,"id":"attic","name":"Attic","instanceId":null})");
    const auto models = models_of("wing");
    for (const bool on_the_ground_too : {false, true}) {
        CAPTURE(on_the_ground_too);
        if (on_the_ground_too)
            text =
                changed(text, {R"("records":[{)",
                               R"("records":[)" + room("attic") + "," +
                                   shape("attic", "ground", R"("20","minZ":"-22","maxX":"22","maxZ":"-20")") + ",{"});
        const map_trace::scratch_folder place;
        const both_formats map(text, place.path, models);
        tally counts;
        compare_map(map, counts, 11);
        const auto scene =
            acquire_scene(scene_manifest{}, map.ten(), scope_of({16, -24, 28, -16}, scene_channels::rooms), {}).scene;
        REQUIRE(scene);
        CHECK(std::ranges::count(scene->surface_view().building.storeys, "attic", &space_storey::id) == 1);
    }
}

TEST_CASE("a floor without cells looks for the ground that it paints where format 9 looks for it") {
    // The first piece lies under the near end of the building. Only its wall reaches over the second one, and the box
    // that format 9 gives the floor ends before it.
    for (const auto& [column, is_taken] : {std::pair{2, true}, std::pair{16, false}}) {
        CAPTURE(column);
        const map_trace::scratch_folder place;
        const both_formats map(painting_map(column), place.path, models_of("wing"));
        tally counts;
        compare_map(map, counts, 3);
        CHECK(counts.with_buildings > 0);
        const auto scope = scope_of({25, -27, 26, -26}, scene_channels::all);
        const auto nine = discover_scene(*map.map, map.nine, scope);
        CHECK(choice_of(discover_scene(scene_manifest{}, map.ten(), scope)) == choice_of(nine));
        CHECK((choice_of(nine).find("patch plaza") != std::string::npos) == is_taken);
        // So a limit that is just enough for format 9 is enough here.
        scene_acquisition_limits limits;
        limits.demand.selected_resources = static_cast<std::int32_t>(nine.metadata_rows);
        limits.patch_scopes = acquire_scene(*map.map, map.nine, scope, {}).work.patch_scopes;
        CHECK(acquire_scene(scene_manifest{}, map.ten(), scope, limits).scene);
        --limits.patch_scopes;
        CHECK_FALSE(acquire_scene(scene_manifest{}, map.ten(), scope, limits).scene);
    }
}

TEST_CASE("a building can stand on a moved floor") {
    const auto text =
        changed(wing_map(), {R"("supportRecipe":)",
                             R"("nativeResourceTransforms":[{"kind":"Surface","ownerId":"ground","transform":)"
                             R"({"x":3,"y":0,"z":0,"yawRadians":0.25,"scale":1},"sourceDigest":")" +
                                 std::string(64, '0') + R"("}],"supportRecipe":)"});
    const map_trace::scratch_folder place;
    const both_formats map(text, place.path, models_of("wing"));
    tally counts;
    compare_map(map, counts, 3);
    CHECK(counts.with_buildings > 0);
}

TEST_CASE("a wall of a building can stand on two lines of the map or of another building") {
    const auto models = models_of("wing");
    for (const bool of_the_map : {true, false}) {
        CAPTURE(of_the_map);
        auto text = wing_map();
        if (of_the_map) {
            std::string lines;
            for (const std::string_view line : {"high", "low"}) {
                lines.append(R"({"type":"chain","id":"far-)").append(line);
                lines.append(R"(","kind":1,"sourcePatch":null,"vertices":[)");
                for (const std::string_view x : {"17", "18"})
                    lines.append(x == "17" ? "" : ",")
                        .append(R"({"vertex":{"surfaceId":"ground","address":{"x":")")
                        .append(x)
                        .append(R"(","z":"2","d":1}},"heightUnits":)")
                        .append(line == "high" ? "300}" : "0}");
                lines.append("]},");
            }
            text = changed(on_lines(text, {"far-", "ground"}),
                           {R"("records":[{)", lines.insert(0, R"("records":[)").append("{")});
        } else {
            const auto list = value_of(value_of(text, "prefabs"), "instances");
            const std::string wing(canonical_items(list).front());
            auto annex = changed_everywhere(changed(wing, {R"("id":"wing")", R"("id":"annex")"}),
                                            {"prefab/wing/", "prefab/annex/"});
            annex = changed(annex, {R"("position":{"x":20,"y":0,"z":-20})", R"("position":{"x":-40,"y":0,"z":30})"});
            annex = changed(changed(annex, {R"("numericId":"101")", R"("numericId":"103")"}),
                            {R"("numericId":"102")", R"("numericId":"104")"});
            // The marker of the model can stand only once in a map.
            annex = changed(annex, {R"("worldId":"prefab/annex/Marker/entry","numericId":null,"removed":false)",
                                    R"("worldId":"prefab/annex/Marker/entry","numericId":null,"removed":true)"});
            annex = changed(annex, {R"("overrides":[)",
                                    R"("overrides":[{"type":"Remove","child":{"kind":"Marker","key":"entry"}},)"});
            // Its lines begin in the home square of the other building, beyond everything that this one has there.
            const auto near =
                changed(wing, {R"("position":{"x":20,"y":0,"z":-20})", R"("position":{"x":-10,"y":0,"z":50})"});
            std::string both("[");
            both.append(on_lines(annex, {"prefab/wing/Record/", "prefab/wing/Surface/sill"}));
            both.append(",").append(near).append("]");
            text = changed(text, {list, both});
            text = changed(text, {R"("numericIdHighWaterMark":"102")", R"("numericIdHighWaterMark":"104")"});
        }
        const map_trace::scratch_folder place;
        const both_formats map(text, place.path, models);
        tally counts;
        compare_map(map, counts, 11);
        window_comparison windows(map, counts);
        CHECK(windows.nine().boxes().find(of_the_map ? "wing" : "annex")->second.max_x > 143);
        CHECK(takes_wing(windows, far_end(windows), scene_channels::rooms));
        if (!of_the_map)
            CHECK(windows.choice({-12, 48, -10, 52}, scene_channels::rooms).find("owner Prefab:annex\n") !=
                  std::string::npos);
    }
}

TEST_CASE("a light stands where its object and its own pose put it") {
    struct lit_map {
        std::string_view name;
        std::string text;
        std::size_t step;
    };
    const auto map_of = [](std::string_view name) {
        return canonical_line(read_bytes(std::filesystem::path("fixtures/map/maps") / name / "whole.json"));
    };
    // One hangs on an object outside of its building with a pose of its own, and one of the map has moved.
    const lit_map maps[] = {
        {"lamp",
         changed(map_of("lamp"),
                 {R"("castShadows":false},"localTransform":{"position":{"x":0,"y":0,"z":0},"yawRadians":0,)",
                  R"("castShadows":false},"localTransform":{"position":{"x":9,"y":0,"z":2},"yawRadians":1,)"}),
         5},
        {"yard",
         with_rows(map_of("yard"),
                   {"nativeResourceTransforms", R"({"kind":"Light","ownerId":"sconce","transform":{"x":60,"y":0,)"
                                                R"("z":30,"yawRadians":0.25,"scale":1},"sourceDigest":")" +
                                                    std::string(64, '0') + "\"}"}),
         71}};
    for (const auto& [name, text, step] : maps) {
        CAPTURE(name);
        const map_trace::scratch_folder place;
        const both_formats map(text, place.path, models_of(name));
        tally counts;
        compare_map(map, counts, step);
        CHECK(counts.with_buildings > 0);
    }
}

TEST_SUITE_END();
