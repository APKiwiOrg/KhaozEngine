#include "map_folder_checks.hpp"
#include "map_folder_rows.hpp"
#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_child_links.hpp"
#include "worlddata/map/scene_dependencies.hpp"
#include "worlddata/map/thing_digests.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <initializer_list>
#include <set>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

using name = std::pair<thing_kind, std::string>;

/// The names of other squares that the things of a square need, as "record exterior".
std::set<std::string> outside_names(const folder_answer<written_files>& answer, square_place of) {
    std::set<std::string> found;
    const auto start = std::string(R"(["ref",)").append(std::to_string(of.x)).append(",").append(std::to_string(of.z));
    for (const auto row : rows_with(answer, folder_kind::reach, start)) {
        const auto cells = canonical_items(row);
        found.insert(std::string(canonical_inside(cells[3])).append(" ").append(canonical_decoded(cells[4])));
    }
    return found;
}

/// The left border of a thing in each square that it reaches, in centimetres.
std::vector<std::pair<square_place, std::int64_t>> reach_of(const folder_answer<written_files>& answer,
                                                            std::string_view thing) {
    std::vector<std::pair<square_place, std::int64_t>> found;
    for (const auto row : rows_with(answer, folder_kind::reach, std::string("\"").append(thing).append("\"")))
        if (const auto cells = canonical_items(row); cells[0] == R"("in")" && canonical_decoded(cells[4]) == thing)
            found.push_back({{number(cells[1]), number(cells[2])}, canonical_int64(cells[8]).value_or(0)});
    return found;
}

/// The border map with another text for some of its things and with models of its own.
struct small_map {
    map_copy folder{"yard"};
    std::string rows = read_bytes("fixtures/map/folder-border.tsv");
    std::string manifest = read_bytes("fixtures/map/maps/yard/assets/manifest");
    std::map<std::string_view, std::string> files;

    /// Puts a new resource beside the one that it was made from.
    void add_resource(std::string_view id, std::string_view path, std::string_view like, std::string text) {
        const auto at = manifest.find(std::string(R"({"reference":{"id":")").append(like).append("\""));
        REQUIRE(at != std::string::npos);
        const auto end = manifest.find('}', manifest.find("\"dependencies\":", at)) + 1;
        const auto hash = manifest.find(R"("sha256":")", at) + 10;
        const auto kind = manifest.substr(hash + 64, end - hash - 64);
        const auto row = std::string(R"({"reference":{"id":")")
                             .append(id)
                             .append(R"(","path":")")
                             .append(path)
                             .append(R"(","sha256":")")
                             .append(hash_of(text))
                             .append(kind)
                             .append(",");
        manifest.insert(at, row);
        files.insert_or_assign(path, std::move(text));
    }
    /// The text of the line that holds a thing.
    [[nodiscard]] std::string row_of(std::string_view id) const {
        const auto at = rows.find(std::string(R"({"id":")").append(id).append("\""));
        REQUIRE(at != std::string::npos);
        const auto start = rows.rfind('\n', at) + 1;
        return rows.substr(start, rows.find('\n', at) + 1 - start);
    }
    [[nodiscard]] folder_answer<written_files> pages() {
        write_rows(folder, split(rows, '\n'));
        files.insert_or_assign("assets/manifest", manifest);
        return pages_of(folder.path(""), yard_models_with(files));
    }
};

} // namespace

TEST_SUITE_BEGIN("map_folder_names");

TEST_CASE("a name leads to its square, leads nowhere or is refused, as the trace says") {
    const auto text = read_bytes("fixtures/map/folder-names.tsv");
    const auto lines = split(text, '\n');
    const auto first = std::ranges::find_if(lines, [](std::string_view line) { return line.starts_with("case\t"); });
    const std::vector<std::string> plain(lines.begin(), first);
    const map_copy folder("yard");
    const auto models = models_of("yard");
    std::size_t cases = 0;
    for (auto line = first; line != lines.end() && !line->empty();) {
        const auto cells = split(*line, '\t');
        CAPTURE(cells[1]);
        ++cases;
        auto rows = plain;
        for (++line; line != lines.end() && !line->empty() && !line->starts_with("case\t"); ++line) {
            if (line->starts_with("add\t")) {
                rows.emplace_back(line->substr(4));
                continue;
            }
            const auto change = split(*line, '\t');
            rows[static_cast<std::size_t>(number(change[1]))].replace(
                static_cast<std::size_t>(number(change[2])), static_cast<std::size_t>(number(change[3])), change[4]);
        }
        const std::vector<std::string_view> views(rows.begin(), rows.end());
        write_rows(folder, views);
        const auto answer = pages_of(folder.path(""), models);
        const std::set<std::string_view> wanted(cells.begin() + 6, cells.end());
        if (*wanted.begin() == "twice") {
            CHECK(refused(answer).fault == folder_fault::number_refused);
            continue;
        }
        if (wanted.begin()->starts_with("no ")) {
            const auto& failure = refused(answer);
            CHECK(failure.fault == folder_fault::missing_target);
            REQUIRE(failure.names);
            const auto target = failure.names->target.value_or(named_thing{"", ""});
            CHECK(std::string("no ").append(target.kind).append(" ").append(target.name) == *wanted.begin());
            continue;
        }
        if (const auto* failure = std::get_if<folder_failure>(&answer)) {
            FAIL_CHECK(describe(*failure));
            continue;
        }
        std::set<std::string> leading;
        for (const auto& name : outside_names(answer, {-1, -1}))
            leading.insert("ref " + name);
        const std::set<std::string> asked(wanted.begin(), wanted.end());
        CHECK(leading == (asked.contains("") ? std::set<std::string>() : asked));
    }
    CHECK(cases > 80);
}

TEST_CASE("a building gives each name that format 9 has a slot for, and all that a scene follows") {
    const auto models = models_of("yard");
    for (const auto* prefab : {"bath", "canopy", "hut", "tower"}) {
        const auto* asset = models->find_prefab(prefab);
        REQUIRE(asset != nullptr);
        for (const auto& child : asset->children) {
            CAPTURE(child.key.key);
            std::set<name> found, slots, followed;
            each_child_link(child, [&](const child_link& link) {
                found.emplace(link.kind, link.id);
                CHECK((link.kind != thing_kind::record || link.patch || child.key.kind == "RoofLink"));
            });
            for (const auto& slot : child.references)
                slots.emplace(kind_of_child(slot.target.kind), slot.target.id);
            const auto failure = scene_dependencies(
                // NOLINTNEXTLINE(bugprone-exception-escape): An exception here has to end the test program.
                child, {&followed, [](void* context, scene_dependency_key key) noexcept {
                            static_cast<std::set<name>*>(context)->emplace(kind_of_child(key.kind), key.id);
                        }});
            CHECK_FALSE(failure.has_value());
            CHECK(std::ranges::includes(found, slots));
            CHECK(std::ranges::includes(found, followed));
        }
    }
}

TEST_CASE("a name in the file of a building leads to its square like one in its changes") {
    small_map map;
    const auto changes = map.pages();
    const std::string dock("surface dock/deck-support/floor");
    REQUIRE(outside_names(changes, {0, -1}).contains(dock));
    const auto reach = reach_of(changes, "wall-dock");
    REQUIRE(reach.size() == 1);

    // The same wall, but in a model that no other building uses.
    const auto row = map.row_of("wall-dock");
    const canonical_object wall(std::string_view(row).substr(row.find('{'), row.size() - row.find('{') - 1));
    auto pavilion =
        changed(read_bytes("fixtures/map/maps/yard/assets/canopy"), {R"("id":"canopy")", R"("id":"pavilion")"});
    std::string children;
    for (const auto change : canonical_items(wall.at("overrides")))
        if (canonical_object(change).at("type") == R"("Add")")
            children.append(",").append(canonical_object(change).at("value"));
    REQUIRE(children.find("dock/deck-support/floor") != std::string::npos);
    pavilion.insert(pavilion.find(R"(],"roofs")"), children);
    // Only a file has a list of roofs, and nobody has the first of these two.
    const auto roofs = pavilion.find(']', pavilion.find(R"("roofs":[)"));
    pavilion.insert(roofs, R"(,{"scope":"World","kind":"Placement","id":"nobody"})"
                           R"(,{"scope":"World","kind":"Placement","id":"stage"})");
    // The new name of the way in is no part of the model.
    auto entries = std::string(wall.at("overrides"));
    map.rows = changed(map.rows, {entries, "[]"});
    auto placed = changed(map.row_of("wall-dock"), {R"("resourceId":"canopy")", R"("resourceId":"pavilion")"});
    placed = changed(std::move(placed), {canonical_inside(wall.at("resourceSha256")), hash_of(pavilion)});
    map.rows = changed(map.rows, {map.row_of("wall-dock"), placed});
    map.add_resource("pavilion", "assets/pavilion", "canopy", pavilion);
    const auto file = map.pages();
    auto names = outside_names(changes, {0, -1});
    CHECK(names.insert("placement stage").second);
    CHECK(outside_names(file, {0, -1}) == names);
    CHECK(reach_of(file, "wall-dock") == reach);
}

TEST_CASE("a floor out of a model stands where its own object stands") {
    small_map map;
    // Two ways to the name dock/alias/deck-support/floor: the object "dock" with the file "alias", which it no longer
    // takes from its model, and the object "dock/alias" with the file "deck-support".
    const auto support = changed_everywhere(read_bytes("fixtures/map/maps/yard/assets/deck-support"),
                                            {R"("floor")", R"("deck-support/floor")"});
    map.add_resource("alias", "assets/alias", "deck-support", support);
    const auto deck = map.manifest.find(R"({"id":"deck")");
    const auto end = map.manifest.find(R"({"id":"lantern")");
    auto shadow = map.manifest.substr(deck, end - deck);
    shadow = changed(std::move(shadow), {R"("id":"deck")", R"("id":"shadow")"});
    shadow =
        changed(std::move(shadow), {R"("supportResourceIds":["deck-support"])", R"("supportResourceIds":["alias"])"});
    shadow = changed(std::move(shadow), {R"("lightResourceIds":["glow-light"])", R"("lightResourceIds":[])"});
    map.manifest.insert(end, shadow);

    const auto dock = map.row_of("dock");
    auto far = changed(dock, {R"("id":"dock")", R"("id":"dock/alias")"});
    far = changed(std::move(far), {R"("x":-2)", R"("x":-60)"});
    const auto retired = std::string("thing\t-1\t-1\tattachment\t")
                             .append(R"({"placementId":"dock","resourceId":"alias","resourceSha256":")")
                             .append(hash_of(support))
                             .append(R"(","kind":"Support","children":[],"retired":true})")
                             .append("\n");
    map.rows =
        changed(map.rows, {dock, changed(dock, {R"("assetId":"deck")", R"("assetId":"shadow")"}) + far + retired});
    map.rows = changed(map.rows, {map.row_of("wall-dock"),
                                  changed_everywhere(map.row_of("wall-dock"),
                                                     {"dock/deck-support/floor", "dock/alias/deck-support/floor"})});
    const auto answer = map.pages();
    CHECK(outside_names(answer, {0, -1}).contains("surface dock/alias/deck-support/floor"));
    CHECK(reach_of(answer, "wall-dock") == std::vector<std::pair<square_place, std::int64_t>>{{{-1, -1}, -6001}});
}

TEST_CASE("the floor beside the name of a brought record leads there only out of the same model or building") {
    small_map map;
    const auto patch_of = [](std::string_view floor) {
        return std::string(R"("anchor":{"surfaceId":")").append(floor).append(R"(","slotX":"0","slotZ":"0"}})");
    };
    // The deck brings a room whose parent is out of a building in the other square.
    const std::string edge("prefab/wall-far/Record/edge"), sill("prefab/wall-far/Surface/sill");
    const auto names_from_decks = [&](std::string_view floor) {
        const auto slot = [](std::string_view path, std::string_view kind, std::string_view id) {
            return std::string(R"(,{"path":"/patches/0/records/0/parent/)")
                .append(path)
                .append(R"(","target":{"scope":"World","kind":")")
                .append(kind)
                .append(R"(","id":")")
                .append(id)
                .append("\"}}");
        };
        const auto room = std::string(R"("records":[{"type":"space","id":"room","kind":2,"parent":{"id":")")
                              .append(edge)
                              .append("\",")
                              .append(patch_of(floor))
                              .append(R"(,"aliasOf":null,"domainTags":[],"walls":[],"portals":[],"links":[]}])");
        auto text = changed(read_bytes("fixtures/map/maps/yard/assets/deck-support"), {R"("records":[])", room});
        text.insert(text.rfind("]}"), slot("anchor/surfaceId", "Surface", floor) + slot("id", "Record", edge));
        map.files.insert_or_assign("assets/deck-support", text);
        return outside_names(map.pages(), {-1, -1});
    };
    CHECK(names_from_decks("exterior").contains("record " + edge));
    const auto from_there = names_from_decks(sill);
    CHECK(from_there.contains("surface " + sill));
    CHECK_FALSE(from_there.contains("record " + edge));

    // A lake lies under the room of the stage. The dock beside it has the same model.
    const auto pond = map.row_of("pond");
    const auto names_from_pond = [&](std::string_view floor) {
        const auto cover = std::string(R"("covers":[{"id":"stage/deck-support/room",)").append(patch_of(floor));
        const auto covered = changed(pond, {R"("covers":[{"id":"exterior",)" + patch_of("exterior"), cover});
        const auto before = map.rows;
        map.rows = changed(before, {pond, covered});
        const auto answer = outside_names(map.pages(), {0, -1});
        map.rows = before;
        return answer;
    };
    const std::string room("record stage/deck-support/room");
    CHECK(names_from_pond("exterior").contains(room));
    CHECK(names_from_pond("dock/deck-support/floor").contains(room));
    // The kiosk stands in the list of its square where the stage stands in the list of the other one.
    auto kiosk = changed(map.row_of("dock"), {R"("id":"dock")", R"("id":"kiosk")"});
    kiosk = changed(changed(std::move(kiosk), {"thing\t-1\t", "thing\t0\t"}), {R"("x":-2)", R"("x":40)"});
    map.rows = changed(map.rows, {map.row_of("post"), kiosk + map.row_of("post")});
    CHECK(names_from_pond("kiosk/deck-support/floor").contains(room));
    const auto from_stage = names_from_pond("stage/deck-support/floor");
    CHECK(from_stage.contains("surface stage/deck-support/floor"));
    CHECK_FALSE(from_stage.contains(room));
}

TEST_CASE("the support of an object may stand on a floor of the map") {
    small_map map;
    const auto plain = map.pages();
    // The hut has a floor of the same file, but it stands nowhere here.
    const auto left = [&](std::string_view floor) {
        map.files.insert_or_assign("assets/deck-support", deck_with_beam(floor));
        return map.pages();
    };
    // Of the two decks the wide one is the only thing that can reach so far to the west.
    const auto on_pier = left("pier");
    CHECK(reach_of(on_pier, "stage").front() == std::pair<square_place, std::int64_t>{{-2, -1}, -7001});
    CHECK(outside_names(on_pier, {-1, -1}) == outside_names(plain, {-1, -1}));
    // This floor has a row in the other square, and a transform moves it.
    const auto on_raft = left("raft");
    CHECK(outside_names(on_raft, {-1, -1}).contains("surface raft"));
    const auto digest = [](const folder_answer<written_files>& answer) {
        return std::string(
            canonical_items(rows_with(answer, folder_kind::reach, R"("placement","stage")").front())[12]);
    };
    const auto before = map.rows;
    map.rows = changed(before, {R"("yawRadians":0.3,)", R"("yawRadians":0.25,)"});
    CHECK(digest(map.pages()) != digest(on_raft));
    map.rows = before;
    // One end on the raft and the other one on the floor of a building, which stand in the order of their names.
    const std::string sill("prefab/wall-far/Surface/sill");
    auto on_both = deck_with_beam("raft");
    const auto second = on_both.find("raft", on_both.find("raft") + 1);
    on_both.replace(second, 4, sill);
    on_both.replace(on_both.rfind("raft"), 4, sill);
    map.files.insert_or_assign("assets/deck-support", on_both);
    const auto stage = map.row_of("stage");
    square_rows rows;
    const auto own = std::string_view(stage).substr(stage.find('{'), stage.size() - stage.find('{') - 1);
    rows.things[static_cast<std::size_t>(thing_list::placement)].push_back(own);
    const khaoz::fp::FpScope scope;
    const outside_things both{{{sill, {20, 0.25, -8, 0, 1}}, {"raft", {10.1, 0, -40.3, 0.3, 1.2}}}, {}};
    CHECK(digest(map.pages()) == "\"" + thing_digests(scope, rows).placement(own, both) + "\"");
    map.files.insert_or_assign("assets/deck-support", deck_with_beam("raft"));
    // The dock itself moves away from the border, then it gives its support away.
    const auto reaches = [](const folder_answer<written_files>& answer, square_place square) {
        return std::ranges::any_of(reach_of(answer, "dock"), [&](const auto& row) { return row.first == square; });
    };
    CHECK(reaches(on_raft, {0, -1}));
    CHECK(reaches(on_raft, {-2, -1}));
    const auto dock = map.row_of("dock");
    const auto beside_dock = [&](std::string_view row) {
        map.rows = changed(before, {dock, std::string(dock).append("thing\t-1\t-1\t").append(row).append("\n")});
        return map.pages();
    };
    const auto moved = beside_dock(
        std::string("transform\t")
            .append(
                R"({"kind":"Placement","ownerId":"dock","transform":{"x":-30,"y":0,"z":-47,"yawRadians":0,"scale":1},)")
            .append(R"("sourceDigest":")")
            .append(64, 'a')
            .append("\"}"));
    CHECK_FALSE(reaches(moved, {0, -1}));
    const auto given_away =
        beside_dock(std::string("attachment\t")
                        .append(R"({"placementId":"dock","resourceId":"deck-support","resourceSha256":")")
                        .append(hash_of(map.files.at("assets/deck-support")))
                        .append(R"(","kind":"Support","children":[],"retired":true})"));
    CHECK_FALSE(reaches(given_away, {-2, -1}));
    map.rows = before;
    // A floor that nobody has places nothing, as in format 9.
    CHECK(reach_of(left("ghost"), "stage") == reach_of(plain, "stage"));
}

TEST_CASE("what a floor or a plant layer of map.json names counts where the map uses it") {
    const map_copy yard("yard");
    const auto models = models_of("yard");
    const auto before = yard.read("map.json");
    REQUIRE_FALSE(outside_names(pages_of(yard.path(""), models), {-1, -1}).contains("surface tower/floor"));
    yard.write({"map.json", changed(before, {R"("surfaceId": "ledge")", R"("surfaceId": "tower/floor")"})});
    std::set<std::pair<std::int32_t, std::int32_t>> squares;
    const auto answer = pages_of(yard.path(""), models);
    for (const auto row : rows_with(answer, folder_kind::reach, R"("surface","tower/floor")"))
        squares.emplace(number(canonical_items(row)[1]), number(canonical_items(row)[2]));
    // The plants of the layer stand in this square, and the tower in the one beside it.
    CHECK(squares == std::set<std::pair<std::int32_t, std::int32_t>>{{-1, -1}});
    yard.write({"map.json", changed(before, {R"("surfaceId": "ledge")", R"("surfaceId": "ghost")"})});
    const auto missing = pages_of(yard.path(""), models);
    const auto& failure = refused(missing);
    CHECK(failure.fault == folder_fault::missing_target);
    CHECK(failure.file == folder_file{folder_kind::settings});
    REQUIRE(failure.names);
    CHECK(failure.names->thing == named_thing{"plantLayer", "moss"});
    CHECK(failure.names->target == named_thing{"surface", "ghost"});
}

TEST_SUITE_END();
