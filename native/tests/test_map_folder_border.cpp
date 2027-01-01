#include "map_folder_border.hpp"

#include "worlddata/map/folder_refusal.hpp"
#include "worlddata/map/thing_digests.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <map>
#include <optional>
#include <ostream>
#include <set>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

// The map and its answers come from C#, so no box and no name here follows from the writer of the pages.

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

/// A thing by the name that format 9 gives to the owner of a scene row.
std::string name_in_scene(const reach_entry& row) {
    if (row.patch)
        return std::string("Patch:").append(row.anchor);
    const auto id = canonical_decoded(row.id);
    switch (row.kind) {
    case thing_kind::placement:
        return "Placement:" + id;
    case thing_kind::instance:
        return "Prefab:" + id;
    case thing_kind::light:
        return "Light:" + id;
    case thing_kind::water:
        return "WaterBody:" + id;
    default:
        return "Record:" + id;
    }
}

/// Every thing that reaches into a square of another one.
template <typename Work> void each_reaching(const map_folder& map, const Work& work) {
    folder_budget budget;
    for (const auto& region : map.start().regions) {
        if (!region.reach)
            continue;
        const auto answer = map.reach(region.place, budget);
        for (const auto& row : given(answer).things)
            work(row);
    }
}

constexpr std::string_view raft_patch = R"(Patch:["raft","0","0"])";

} // namespace

REGISTER_EXCEPTION_TRANSLATOR(const folder_refused& refused) {
    return doctest::String(describe(refused.detail).c_str());
}

TEST_SUITE_BEGIN("map_folder_border");

TEST_CASE("what reaches over the border of two regions stands on the page of the other one") {
    const border_map border;
    border.write_all_pages();
    const opened folder(border.folder);
    auto wanted = border.touched;
    for (const auto& [name, points] : border.points) {
        auto all = points;
        // A building has one box around its points and around the place where it stands.
        if (const auto home = border.homes.at(name); name.starts_with("Prefab:"))
            all.add(64 * home.first + 32, 64 * home.second + 32);
        for (const auto& square : all.squares(name.starts_with("Record:")))
            wanted.emplace(square, name);
    }
    // A square names nothing of its own but the raft, which is turned. A marker is a point.
    std::erase_if(wanted, [&](const auto& row) {
        if (row.second == raft_patch)
            return false;
        const auto home = border.homes.find(row.second);
        return home == border.homes.end() ? row.second.starts_with("Marker:") : row.first == home->second;
    });
    std::set<std::pair<place, std::string>> found;
    each_reaching(folder.map(), [&](const reach_entry& row) {
        const auto name = name_in_scene(row);
        CAPTURE(name);
        CHECK(found.emplace(place{row.square.x, row.square.z}, name).second);
        const auto points = border.points.find(name);
        if (points == border.points.end())
            return;
        CHECK(static_cast<double>(row.box[0]) <= 100 * points->second.min_x);
        CHECK(static_cast<double>(row.box[1]) <= 100 * points->second.min_z);
        CHECK(static_cast<double>(row.box[2]) >= 100 * points->second.max_x);
        CHECK(static_cast<double>(row.box[3]) >= 100 * points->second.max_z);
    });
    CHECK(found == wanted);
}

TEST_CASE("the markers and the models that only a building brings") {
    const border_map border;
    border.write_all_pages();
    const opened folder(border.folder);
    std::set<std::string, std::less<>> markers, assets;
    for (const auto& region : folder.map().start().regions) {
        if (!region.places)
            continue;
        const auto page = border.folder.read(folder_path({folder_kind::places, region.place}).value_or(""));
        for (const auto row : split(page, '\n'))
            if (row.starts_with('['))
                markers.emplace(row);
    }
    CHECK(markers == border.markers);
    folder_budget budget;
    const auto models = folder.map().models(budget);
    for (const auto& model : given(models).models)
        if (!model.prefab)
            assets.insert(canonical_decoded(model.id));
    CHECK(assets == border.assets);
}

TEST_CASE("the children of a building share the page of its escaped name") {
    std::string others;
    for (int n = 1000; n < 9000; ++n)
        others.append(R"({"placement":{"id":"n)")
            .append(std::to_string(n))
            .append(R"(","kind":"item","x":2,"z":-2,"y":0,"yaw":0,"scale":1,"tags":[],"assetId":"item"}})"
                    "\n\n");
    const border_map border;
    constexpr std::string_view post = R"({"placement":{"id":"post")";
    border.folder.write(
        {border_map::things_file, changed(border.folder.read(border_map::things_file), {post, others.append(post)})});
    border.write_all_pages();
    const opened folder(border.folder);
    const auto buckets = folder.map().start().id_buckets;
    REQUIRE(buckets >= 4);
    CHECK(std::ranges::any_of(border.children,
                              [](std::string_view name) { return name.starts_with("prefab/mill%2F%C3%A4%20%251/"); }));
    for (const auto& name : border.children) {
        CAPTURE(name);
        const auto first_part = std::string_view(name).substr(0, name.find('/', std::string_view("prefab/").size()));
        folder_budget budget;
        const auto page = folder.map().ids(id_bucket_of(first_part, buckets), budget);
        CHECK(std::ranges::any_of(given(page).ids,
                                  [&](const id_entry& row) { return canonical_decoded(row.id) == name; }));
    }
}

TEST_CASE("things may stand on the floor that the model of an object brings") {
    const border_map border;
    REQUIRE(border.brought == std::vector<std::string>{"stage/glow-light/glow", "stage/deck-support/floor"});
    border.write_all_pages();
    const opened folder(border.folder);
    folder_budget budget;
    std::set<std::string> links;
    const auto page = folder.map().reach({0, -1}, budget);
    for (const auto& row : given(page).names)
        if (row.owner == square_place{-1, -1}) {
            CHECK(row.kind == thing_kind::surface);
            CHECK(row.square == square_place{0, -1});
            // The marker and the mask in the other square share one row.
            CHECK(links.insert(canonical_decoded(row.id)).second);
        }
    // Only a wall names the floor of the dock.
    CHECK(links == std::set<std::string>{"dock/deck-support/floor", "stage/deck-support/floor"});
    for (const auto& name : border.brought) {
        CAPTURE(name);
        const auto found = folder.map().find_name(name, budget);
        CHECK(std::get<std::vector<name_home>>(found).empty());
    }
    // Format 9 saves no object on such a floor.
    constexpr std::string_view file = "pieces/s_-1_-1.things.jsonl";
    constexpr std::string_view stage = R"("id":"stage","kind":"deck","x":-2,"z":-56,"y":0,"yaw":0,"scale":1,"tags":[])";
    const auto on_dock =
        std::string(stage).append(R"(,"supportBinding":{"kind":"Surface","surfaceId":"dock/deck-support/floor"})");
    border.folder.write({file, changed(border.folder.read(file), {stage, on_dock})});
    const auto answer = border.pages();
    const auto& failure = refused(answer);
    CHECK(failure.fault == folder_fault::missing_target);
    REQUIRE(failure.names);
    CHECK(failure.names->thing == named_thing{"placement", "stage"});
    CHECK(failure.names->target == named_thing{"surface", "dock/deck-support/floor"});
}

TEST_CASE("a building follows a chain only in the patch that it says") {
    const border_map border;
    constexpr std::string_view gate = R"("gate-top")";
    CHECK_FALSE(rows_with(border.pages(), folder_kind::reach, gate).empty());
    constexpr std::string_view band = R"("bandTop":{"id":"door-top","anchor":{"surfaceId":"hall-floor","slotX":)";
    const auto here = std::string(band).append(R"("0")"), beside = std::string(band).append(R"("1")");
    border.folder.write(
        {border_map::things_file, changed(border.folder.read(border_map::things_file), {here, beside})});
    CHECK(rows_with(border.pages(), folder_kind::reach, gate).empty());
}

TEST_CASE("a floor and a room of a model go with their names in its support file") {
    const border_map border;
    constexpr std::string_view file = "pieces/s_-1_-1.things.jsonl";
    const auto plain = read_bytes("fixtures/map/maps/yard/assets/deck-support"),
               hut = read_bytes("fixtures/map/maps/yard/assets/hut");
    const auto refused_sign = [&](const std::shared_ptr<const verified_assets>& models, const named_thing& target) {
        const auto answer = border.pages(models);
        const auto& failure = refused(answer);
        CHECK(failure.fault == folder_fault::missing_target);
        CHECK(folder_path(failure.file) == file);
        REQUIRE(failure.names);
        CHECK(failure.names->thing == named_thing{"marker", "near-sign"});
        CHECK(failure.names->target == target);
    };
    // Whoever opens the map with other models hears it from the model, before anybody makes a page again.
    const auto changed_deck = [&](const std::shared_ptr<const verified_assets>& made,
                                  const std::shared_ptr<const verified_assets>& now) {
        border.write_all_pages(made);
        opened folder(border.folder);
        folder_budget budget;
        CHECK_FALSE(folder.map().check_models(*made, budget).has_value());
        const auto failure = folder.map().check_models(*now, budget);
        REQUIRE(failure.has_value());
        const auto& found = failure.value_or(folder_failure{});
        CHECK(found.fault == folder_fault::models_changed);
        REQUIRE(found.names);
        CHECK(found.names->thing == named_thing{"asset", "deck"});
    };
    // The hut stands nowhere here, but its deck has the same floor.
    constexpr std::string_view plank = R"(deck-support/oak \u0022plank\u0022\\)";
    const auto renamed = yard_models_with(
        {{"assets/deck-support", changed_everywhere(plain, {R"("floor")", R"("oak \u0022plank\u0022\\")"})},
         {"assets/hut", changed_everywhere(hut, {"deck-support/floor", plank})}});
    changed_deck(border.models, renamed);
    refused_sign(renamed, {"surface", "stage/deck-support/floor"});
    // Who stands on the floor has to write its name in the same way.
    std::map<std::string_view, std::string> before;
    for (const std::string_view things : {file, border_map::things_file}) {
        before[things] = border.folder.read(things);
        border.folder.write({things, changed_everywhere(before[things], {"deck-support/floor", plank})});
    }
    const auto stage_plank = std::string("stage/").append(plank);
    CHECK_FALSE(rows_with(border.pages(renamed), folder_kind::reach, stage_plank).empty());
    for (const auto& [things, text] : before)
        border.folder.write({things, text});

    border.folder.write({file, changed(border.folder.read(file),
                                       {R"("supportBinding":{"kind":"Surface","surfaceId":"stage/deck-support/floor"})",
                                        R"("supportBinding":{"kind":"Space","spaceId":"stage/deck-support/room",)"
                                        R"("referenceY":0,"searchBelow":4,"searchAbove":4})"})});
    refused_sign(border.models, {"record", "stage/deck-support/room"});
    const auto with_room = yard_models_with(
        {{"assets/deck-support",
          changed(plain,
                  {R"("records":[])", R"("records":[{"type":"space","id":"room","kind":2,"parent":null,"aliasOf":null,)"
                                      R"("domainTags":[],"walls":[],"portals":[],"links":[]}])"})}});
    changed_deck(with_room, border.models);
}

namespace {

/// The stage has given its light away, and that light is gone. So its model brings it no longer under this id.
void give_light_away(const border_map& border) {
    constexpr std::string_view file = "pieces/s_-1_-1.things.jsonl";
    const auto given_away =
        std::string(R"({"attachment":{"placementId":"stage","resourceId":"glow-light","resourceSha256":")")
            .append("bf31fed63e085cf0238c94528de5cd48d5a0b9014d0cab129ef155528dbe3713")
            .append(R"(","kind":"Light","children":[{"localChild":{"kind":"Light","key":"stage/glow-light/glow"},)")
            .append(R"("worldId":"stage/glow-light/glow","anchor":null,"ownerLocalPose":{"x":0,"y":0,"z":0,)")
            .append(R"("yawRadians":0,"scale":1},"sourceDigest":")")
            .append(64, 'a')
            .append("\"}],\"retired\":true}}\n\n{\"marker\"");
    border.folder.write({file, changed(border.folder.read(file), {R"({"marker")", given_away})});
}

} // namespace

TEST_CASE("a light file with a new id and the same bytes is another model") {
    const border_map border;
    give_light_away(border);
    const auto renamed =
        yard_models_with({{"assets/manifest", changed_everywhere(read_bytes("fixtures/map/maps/yard/assets/manifest"),
                                                                 {R"("glow-light")", R"("glow-light-2")"})}});
    const auto reach_of_stage = [&](const std::shared_ptr<const verified_assets>& models) {
        border.write_all_pages(models);
        const opened folder(border.folder);
        std::optional<std::array<std::int64_t, 4>> box;
        each_reaching(folder.map(), [&](const reach_entry& row) {
            if (name_in_scene(row) == "Placement:stage")
                box = {row.box[0], row.box[1], row.box[2], row.box[3]};
        });
        return box;
    };
    // Each call writes the folder, and the pages of the known models have to be the last.
    const auto with_renamed = reach_of_stage(renamed);
    CHECK(with_renamed != reach_of_stage(border.models));
    opened folder(border.folder);
    folder_budget budget;
    const auto failure = folder.map().check_models(*renamed, budget);
    REQUIRE(failure.has_value());
    const auto& found = failure.value_or(folder_failure{});
    CHECK(found.fault == folder_fault::models_changed);
    REQUIRE(found.names);
    CHECK(found.names->thing == named_thing{"asset", "deck"});
}

TEST_CASE("nothing else may have a name that a model brings, and no transform moves it") {
    const border_map border;
    const auto check = [&](const text_change& change) {
        CAPTURE(change.to);
        const auto before = border.folder.read(border_map::things_file);
        border.folder.write({border_map::things_file, changed(before, change)});
        const auto answer = border.pages();
        border.folder.write({border_map::things_file, before});
        CHECK(refused(answer).fault == folder_fault::number_refused);
    };
    const text_change taken_glow{R"({"light":{"payloadVersion":1,"id":"lantern")",
                                 R"({"light":{"payloadVersion":1,"id":"stage/glow-light/glow")"};
    check(taken_glow);
    check({R"({"surface":{"id":"raft")", R"({"surface":{"id":"stage/deck-support/floor")"});
    constexpr std::string_view sill = R"("worldId":"prefab/wall-other/Surface/sill","numericId":null,"removed":false)";
    check({sill, R"("worldId":"stage/deck-support/floor","numericId":null,"removed":false)"});
    // The floor of the dock and a chain of a building, on which walls of others stand. Each transform rests, as in
    // format 9, although it stands beside the thing that brings the name.
    const auto still = pages_without_digests(border.pages());
    for (const auto& [file, before_row, kind, name] :
         {std::array<std::string_view, 4>{"pieces/s_-1_-1.things.jsonl", R"({"marker")", "Surface",
                                          "dock/deck-support/floor"},
          {border_map::things_file, R"({"transform":{"kind":"Surface","ownerId":"raft")", "Record",
           "prefab/wall-far/Record/edge"}}) {
        CAPTURE(name);
        const auto resting = std::string(R"({"transform":{"kind":")")
                                 .append(kind)
                                 .append(R"(","ownerId":")")
                                 .append(name)
                                 .append(R"(","transform":{"x":-2,"y":1,"z":-56,"yawRadians":0,"scale":1},)")
                                 .append(R"("sourceDigest":")")
                                 .append(64, 'a')
                                 .append("\"}}\n\n")
                                 .append(before_row);
        const auto before = border.folder.read(file);
        border.folder.write({file, changed(before, {before_row, resting})});
        CHECK(pages_without_digests(border.pages()) == still);
        border.folder.write({file, before});
    }

    give_light_away(border);
    const auto things = border.folder.read(border_map::things_file);
    border.folder.write({border_map::things_file, changed(things, taken_glow)});
    CHECK_FALSE(rows_with(border.pages(), folder_kind::ids, R"("stage/glow-light/glow")").empty());

    // The names of a building that is gone stay kept, whatever a model brings.
    auto text = changed(things, {sill, R"("worldId":"stage/deck-support/floor","numericId":null,"removed":false)"});
    const auto building = text.find(R"({"instance":{"id":"wall-other")");
    text.insert(text.find("}}\n", building), R"(,"removed":true)");
    border.folder.write({border_map::things_file, text});
    border.write_all_pages();
    const opened folder(border.folder);
    folder_budget budget;
    const auto found = folder.map().find_name("stage/deck-support/floor", budget);
    CHECK(std::get<std::vector<name_home>>(found) == std::vector<name_home>{{{0, -1}, thing_kind::surface, true}});
}

TEST_CASE("a thing changes with the floor or the chain that it stands on, and with no other one") {
    const border_map border;
    const auto digests = [&] {
        border.write_all_pages();
        const opened folder(border.folder);
        std::map<std::string, short_digest, std::less<>> found;
        each_reaching(folder.map(), [&](const reach_entry& row) { found.emplace(name_in_scene(row), row.digest); });
        return found;
    };
    const auto check = [&](const text_change& change, const std::set<std::string, std::less<>>& changing) {
        CAPTURE(change.to);
        const auto text = border.folder.read(border_map::things_file);
        const auto before = digests();
        border.folder.write({border_map::things_file, changed(text, change)});
        const auto after = digests();
        border.folder.write({border_map::things_file, text});
        REQUIRE(after.size() == before.size());
        std::set<std::string, std::less<>> found;
        for (const auto& [name, digest] : before)
            if (after.at(name) != digest)
                found.insert(name);
        CHECK(found == changing);
    };
    check({R"("yawRadians":0.3,)", R"("yawRadians":0.25,)"}, {std::string(raft_patch), "Prefab:wall-raft"});
    constexpr std::string_view raft = R"({"transform":{"kind":"Surface","ownerId":"raft")";
    const auto door_top = std::string(R"({"transform":{"kind":"Record","ownerId":"door-top","transform":)")
                              .append(R"({"x":0,"y":1,"z":0,"yawRadians":0,"scale":1},"sourceDigest":")")
                              .append(64, 'a')
                              .append("\"}}\n\n")
                              .append(raft);
    check({raft, door_top}, {"Prefab:gate-top", "Record:door-top", "Record:hall-door"});
    // The second end of a chain in one building, which the strip of another one follows.
    check({R"("x":"-89")", R"("x":"-88")"},
          {"Prefab:gate-low", "Prefab:wall-far", "Prefab:wall-long", "Prefab:wall-low"});
}

TEST_CASE("a building counts the chain of another one as the row that it would have alone") {
    // Worked out from the format text, by hand and not with this code.
    const border_map border;
    const auto answer = border.pages();
    const auto rows = rows_with(answer, folder_kind::reach, R"("wall-long")");
    REQUIRE_FALSE(rows.empty());
    CHECK(canonical_items(rows.front())[12] == R"("659f64bcd6ba45333f4fc3171e3cfa72")");
}

TEST_CASE("the digest of a record covers each moved floor under its points") {
    const khaoz::fp::FpScope scope;
    const border_map border;
    const square_rows nothing;
    const thing_digests things(scope, nothing);
    const auto digest_with = [&](std::string_view record, std::optional<std::string_view> moved) {
        return things.record(border.records.at(std::string(record)),
                             {[&](std::string_view floor) {
                                  return floor == moved ? std::optional<std::string_view>(
                                                              R"({"x":0,"y":1,"z":0,"yawRadians":0,"scale":1})")
                                                        : std::nullopt;
                              },
                              [](std::string_view) { return std::string("the digest of a chain"); }});
    };
    const std::set<std::string_view> floors{R"("exterior")", R"("hall-ceiling")", R"("hall-floor")",
                                            R"("pier")",     R"("quay")",         R"("raft")"};
    using under = std::pair<std::string_view, std::set<std::string_view>>;
    for (const auto& [record, carrying] : {under{"door-top", {R"("hall-ceiling")"}},
                                           {"hall-door", {R"("hall-floor")"}},
                                           {"quay-seam", {R"("pier")", R"("quay")"}},
                                           {"quay-hatch", {R"("pier")"}},
                                           {"exterior-domain", {R"("exterior")"}}}) {
        CAPTURE(record);
        const auto still = digest_with(record, std::nullopt);
        for (const auto floor : floors) {
            CAPTURE(floor);
            CHECK((digest_with(record, floor) != still) == carrying.contains(floor));
        }
    }
}

TEST_SUITE_END();
