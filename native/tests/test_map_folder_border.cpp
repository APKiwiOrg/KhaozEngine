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
    for (const auto& [name, points] : border.points)
        for (const auto& square : points.squares())
            wanted.emplace(square, name);
    // A square names nothing of its own, and a marker is a point.
    std::erase_if(wanted, [&](const auto& row) {
        const auto home = border.homes.find(row.second);
        return home == border.homes.end() ? row.second == "Marker:sign" : row.first == home->second;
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
    std::vector<name_entry> links;
    const auto page = folder.map().reach({0, -1}, budget);
    for (const auto& row : given(page).names)
        if (canonical_decoded(row.id).starts_with("stage/"))
            links.push_back(row);
    // The object, the marker, the mask and the wall in the other square share one row.
    REQUIRE(links.size() == 1);
    CHECK(links[0].kind == thing_kind::surface);
    CHECK(links[0].id == R"("stage/deck-support/floor")");
    CHECK(links[0].square == square_place{0, -1});
    CHECK(links[0].owner == square_place{-1, -1});
    for (const auto& name : border.brought) {
        CAPTURE(name);
        const auto found = folder.map().find_name(name, budget);
        CHECK(std::get<std::vector<name_home>>(found).empty());
    }
}

TEST_CASE("a floor and a room of a model go with their names in its support file") {
    const border_map border;
    constexpr std::string_view file = "pieces/s_-1_-1.things.jsonl";
    const auto plain = read_bytes("fixtures/map/maps/yard/assets/deck-support"),
               hut = read_bytes("fixtures/map/maps/yard/assets/hut");
    const auto refused_guest = [&](const std::shared_ptr<const verified_assets>& models, const named_thing& target) {
        const auto answer = border.pages(models);
        const auto& failure = refused(answer);
        CHECK(failure.fault == folder_fault::missing_target);
        CHECK(folder_path(failure.file) == file);
        REQUIRE(failure.names);
        CHECK(failure.names->thing == named_thing{"placement", "near-guest"});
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
    const auto renamed =
        yard_models_with({{"assets/deck-support", changed_everywhere(plain, {R"("floor")", R"("plank")"})},
                          {"assets/hut", changed_everywhere(hut, {"support/floor", "support/plank"})}});
    changed_deck(border.models, renamed);
    refused_guest(renamed, {"surface", "stage/deck-support/floor"});

    border.folder.write({file, changed(border.folder.read(file),
                                       {R"("supportBinding":{"kind":"Surface","surfaceId":"stage/deck-support/floor"})",
                                        R"("supportBinding":{"kind":"Space","spaceId":"stage/deck-support/room"})"})});
    refused_guest(border.models, {"record", "stage/deck-support/room"});
    const auto with_room = yard_models_with(
        {{"assets/deck-support",
          changed(plain,
                  {R"("records":[])", R"("records":[{"type":"space","id":"room","kind":2,"parent":null,"aliasOf":null,)"
                                      R"("domainTags":[],"walls":[],"portals":[],"links":[]}])"})}});
    changed_deck(with_room, border.models);
}

TEST_CASE("a light file with a new id and the same bytes is another model") {
    const border_map border;
    constexpr std::string_view file = "pieces/s_-1_-1.things.jsonl";
    // The object once gave its light away, and that light is gone. So the model brings it no longer under this id.
    const auto given_away =
        std::string(R"({"attachment":{"placementId":"stage","resourceId":"glow-light","resourceSha256":")")
            .append("bf31fed63e085cf0238c94528de5cd48d5a0b9014d0cab129ef155528dbe3713")
            .append(R"(","kind":"Light","children":[{"localChild":{"kind":"Light","key":"stage/glow-light/glow"},)")
            .append(R"("worldId":"stage/glow-light/glow","anchor":null,"ownerLocalPose":{"x":0,"y":0,"z":0,)")
            .append(R"("yawRadians":0,"scale":1},"sourceDigest":")")
            .append(64, 'a')
            .append("\"}],\"retired\":true}}\n\n{\"plantMask\"");
    border.folder.write({file, changed(border.folder.read(file), {R"({"plantMask")", given_away})});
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
    CHECK(reach_of_stage(renamed) != reach_of_stage(border.models));
    opened folder(border.folder);
    folder_budget budget;
    const auto failure = folder.map().check_models(*renamed, budget);
    REQUIRE(failure.has_value());
    const auto& found = failure.value_or(folder_failure{});
    CHECK(found.fault == folder_fault::models_changed);
    REQUIRE(found.names);
    CHECK(found.names->thing == named_thing{"asset", "deck"});
}

TEST_CASE("nothing else may have a name that a model brings, and nothing may move it") {
    const border_map border;
    const auto check = [&](const text_change& change, folder_fault fault,
                           std::string_view file = border_map::things_file) {
        CAPTURE(change.to);
        const auto before = border.folder.read(file);
        border.folder.write({file, changed(before, change)});
        const auto answer = border.pages();
        border.folder.write({file, before});
        CHECK(refused(answer).fault == fault);
    };
    check({R"({"light":{"payloadVersion":1,"id":"lantern")",
           R"({"light":{"payloadVersion":1,"id":"stage/glow-light/glow")"},
          folder_fault::number_refused);
    check({R"({"surface":{"id":"raft")", R"({"surface":{"id":"stage/deck-support/floor")"},
          folder_fault::number_refused);
    constexpr std::string_view sill = R"("worldId":"prefab/wall-other/Surface/sill","numericId":null,"removed":false)";
    check({sill, R"("worldId":"stage/deck-support/floor","numericId":null,"removed":false)"},
          folder_fault::number_refused);
    // Format 9 does not move it in a scene either. This transform would stand beside the stage.
    const auto moving =
        std::string(R"({"transform":{"kind":"Surface","ownerId":"stage/deck-support/floor","transform":)")
            .append(R"({"x":-2,"y":1,"z":-56,"yawRadians":0,"scale":1},"sourceDigest":")")
            .append(64, 'a')
            .append("\"}}\n\n{\"plantMask\"");
    check({R"({"plantMask")", moving}, folder_fault::missing_target, "pieces/s_-1_-1.things.jsonl");

    // The names of a building that is gone stay kept, whatever a model brings.
    auto text = changed(border.folder.read(border_map::things_file),
                        {sill, R"("worldId":"stage/deck-support/floor","numericId":null,"removed":false)"});
    const auto building = text.find(R"({"instance":{"id":"wall-other")");
    text.insert(text.find("}}\n", building), R"(,"removed":true)");
    border.folder.write({border_map::things_file, text});
    border.write_all_pages();
    const opened folder(border.folder);
    folder_budget budget;
    const auto found = folder.map().find_name("stage/deck-support/floor", budget);
    CHECK(std::get<std::vector<name_home>>(found) == std::vector<name_home>{{{0, -1}, thing_kind::surface, true}});
}

TEST_CASE("a change of a building may name a floor or a medium of map.json, and no other one") {
    const border_map border;
    const auto before = border.folder.read(border_map::things_file);
    REQUIRE(std::holds_alternative<std::vector<written_file>>(border.pages()));
    struct renamed {
        std::string_view building;
        text_change name;
    };
    // The last one is a floor of another building.
    for (const auto& [building, name] :
         {renamed{"wall-pier", {R"("pier")", R"("dock")"}},
          {"pool", {R"("brine")", R"("mud")"}},
          {"wall-other", {R"("prefab/wall-own/Surface/sill")", R"("prefab/wall-own/Surface/silt")"}}}) {
        CAPTURE(building);
        const auto row = before.find(std::string(R"({"instance":{"id":")").append(building).append("\""));
        REQUIRE(row != std::string::npos);
        auto text = before.substr(row, before.find('\n', row) - row);
        const auto size = text.size();
        text = changed_everywhere(std::move(text), name);
        border.folder.write({border_map::things_file, std::string(before).replace(row, size, text)});
        const auto answer = border.pages();
        const auto& failure = refused(answer);
        CHECK(failure.fault == folder_fault::missing_target);
        CHECK(failure.line == static_cast<std::uint64_t>(std::ranges::count(before.substr(0, row), '\n') + 1));
    }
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
    check({R"("yawRadians":0.3,)", R"("yawRadians":0.25,)"}, {"Prefab:wall-raft"});
    constexpr std::string_view raft = R"({"transform":{"kind":"Surface","ownerId":"raft")";
    const auto door_top = std::string(R"({"transform":{"kind":"Record","ownerId":"door-top","transform":)")
                              .append(R"({"x":0,"y":1,"z":0,"yawRadians":0,"scale":1},"sourceDigest":")")
                              .append(64, 'a')
                              .append("\"}}\n\n")
                              .append(raft);
    check({raft, door_top}, {"Record:door-top", "Record:hall-door"});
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
