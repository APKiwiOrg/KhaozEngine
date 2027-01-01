#include "map_folder_checks.hpp"
#include "map_folder_rows.hpp"
#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_check_files.hpp"
#include "worlddata/map/folder_check_links.hpp"
#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/folder_links.hpp"
#include "worlddata/map/open_map.hpp"
#include "worlddata/map/refusal_error.hpp"
#include "worlddata/map/root_table.hpp"
#include "worlddata/map/surface_incidence.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <functional>
#include <map>
#include <memory>
#include <optional>
#include <ostream>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

std::string yard() { return canonical_line(read_bytes("fixtures/map/maps/yard/whole.json")); }

/// Yard with the first hut far in the east, so that names cross squares in both directions.
std::string far_hut() {
    auto map =
        changed(yard(), {R"("position":{"x":2.25,"y":0.25,"z":-3.125})", R"("position":{"x":200,"y":0.25,"z":130})"});
    return with_rows(std::move(map), {"roofs", R"({"scope":"World","kind":"Placement","id":"tower/roof"})"});
}

std::string marker(std::string_view id, std::string_view room) {
    return R"({"payloadVersion":2,"id":")" + std::string(id) + R"(","name":")" + std::string(id) +
           R"(","position":{"x":70,"y":0,"z":-3},)" +
           R"("yawRadians":0,"role":"landmark","enabled":true,"tags":[],"heightMode":"Support",)" +
           R"("supportBinding":{"kind":"Space","spaceId":")" + std::string(room) +
           R"(","referenceY":0,"searchBelow":1,"searchAbove":1}})";
}

std::unique_ptr<open_map> map_in(std::string_view text) {
    auto map = open_map::from_memory(text);
    if (const auto* refused = std::get_if<refusal>(&map)) {
        CAPTURE(static_cast<int>(refused->reason));
        CAPTURE(refused->field_path().view());
        FAIL("the map does not open");
    }
    return std::get<std::unique_ptr<open_map>>(std::move(map));
}

std::unique_ptr<map_links> names_of(const open_map& map, const std::shared_ptr<const verified_assets>& models,
                                    folder_budget& budget, conversion::conversion_memory& memory) {
    link_reader reader(budget, memory, map);
    const auto lease = map.lease();
    for (const auto& patch : lease.picture().root->patches())
        reader.add_patch(patch);
    return reader.finish(models);
}

std::vector<written_file> written(const open_map& map, const std::shared_ptr<const verified_assets>& models,
                                  folder_budget& budget) {
    auto answer = convert_folder(map, models, budget, convert_work::write_only);
    if (const auto* failure = std::get_if<convert_failure>(&answer)) {
        CAPTURE(static_cast<int>(failure->fault));
        CAPTURE(failure->kind.view());
        CAPTURE(failure->name());
        FAIL("the map did not convert");
    }
    return std::move(std::get<converted_folder>(answer).files);
}

/// The names of a map and what the pages of its finished folder say about them.
/// Reads the finished files as the check does.
void read_places(const open_map& map, const map_links& links, std::span<const written_file> files,
                 const std::shared_ptr<const verified_assets>& models, check::folder_places& places,
                 conversion::conversion_memory& memory, folder_budget& budget) {
    const khaoz::fp::FpScope scope;
    check::fact_list facts(memory);
    const auto input = load_expansion_input(map.lease(), false);
    check::add_old_squares(facts, *input, links, check::moves_of(*input), scope, memory, places);
    check::finished_files finished(files, budget);
    static_cast<void>(check::reopen(finished, facts, places, models.get(), budget));
}

class linked_map {
  public:
    explicit linked_map(const std::string& text) {
        const auto map = map_in(text);
        const auto models = models_of("yard");
        links_ = names_of(*map, models, budget_, memory_);
        const auto files = written(*map, models, budget_);
        for (const auto& file : files)
            if (file.name.kind == folder_kind::reach)
                pages_.push_back(read_reach_page(folder_bytes_of(file.text), file.name.place, R"("yard")", budget_));
        read_places(*map, *links_, files, models, places_, memory_, budget_);
    }

    [[nodiscard]] map_links& links() noexcept { return *links_; }
    [[nodiscard]] check::folder_places& places() noexcept { return places_; }
    [[nodiscard]] folder_budget& budget() noexcept { return budget_; }
    [[nodiscard]] std::span<const reach_page> pages() const noexcept { return pages_; }
    [[nodiscard]] std::optional<check_failure> compared(check_report& report) {
        return places_.compare(*links_, report);
    }

  private:
    folder_budget budget_;
    conversion::conversion_memory memory_{budget_};
    std::unique_ptr<map_links> links_;
    std::vector<reach_page> pages_;
    check::folder_places places_{memory_};
};

/// The rows of a small map of format 10 as one text of format 9, the only form that gives names to the link check.
std::string whole_map(std::span<const std::string_view> lines) {
    std::map<std::string_view, std::string, std::less<>> lists;
    std::string text, patches;
    constexpr std::string_view layer = R"({"layer":1,)";
    const auto add = [](std::string& list, std::string_view row) { list.append(list.empty() ? "" : ",").append(row); };
    for (const auto line : lines) {
        const auto cells = split(line, '\t');
        if (cells.front() == "settings")
            text = cells[1];
        else if (cells.front() == "patch")
            add(patches, cells[3]);
        else if (cells.front() != "thing")
            continue;
        else if (cells[4].starts_with(layer))
            add(lists[cells[3]], "{" + std::string(cells[4].substr(layer.size())));
        else
            add(lists[cells[3]], cells[4]);
    }
    const auto list = [&](std::string_view name, thing_list from) {
        return "\"" + std::string(name) + "\":[" + lists[thing_list_names[static_cast<std::size_t>(from)]] + "]";
    };
    const auto into = [&](std::string_view open, std::string_view rows) {
        text = changed(std::move(text), {open, std::string(open).append(rows).append(",")});
    };
    const auto members = members_of(type_named("MapDocument"));
    const auto terrain = std::ranges::find(members, "terrain", &table_member::name);
    using enum thing_list;
    if (const auto& floors = lists["surface"]; !floors.empty())
        into(R"("surfaces":[)", floors);
    constexpr std::string_view floor = R"("WorldY0"},"role":)";
    for (auto at = text.find(floor); at != std::string::npos; at = text.find(floor, at + floor.size() + 20))
        text.insert(at + 11, R"("semanticSha256":"",)");
    text = changed(std::move(text), {R"("formatVersion":10)", R"("formatVersion":9)"});
    text = changed(std::move(text), {R"("squareMetres":64,"regionSquares":8)",
                                     R"("tileSize":64,"terrain":)" + std::string(terrain->fallback)});
    into("{", list("placements", placement) + "," + list("spawns", spawn) + "," + list("playerSpawns", player_spawn) +
                  "," + list("nativeResourceTransforms", transform) + "," + list("regions", area) +
                  R"(,"surfacePatches":[)" + patches + "]");
    into(R"("water":{)", list("bodies", water));
    into(R"("prefabs":{)",
         list("instances", instance) + "," + list("transfers", transfer) + "," + list("attachments", attachment));
    into(R"("buildingIntent":{)", list("roofLinks", roof_link) + "," + list("roofGroups", roof_group) + "," +
                                      list("lights", light) + "," + list("markers", marker) + "," +
                                      list("roofs", roof) + "," + list("storeys", storey));
    text = changed(std::move(text), {R"("number":1,)", list("exceptionMasks", plant_mask) + R"(,"chunks":[],)"});
    text = changed(std::move(text), {R"("firstX":0,"firstZ":0,)", list("ownerSupports", plant_owner) + ","});
    return text;
}

struct lost_row {
    std::string name;
    bool floor;
    square_place square;
    square_place home;
};

/// The rows of the records and the floors of a map. Each one is taken away by itself, and the check has to name the
/// thing and the square.
std::vector<lost_row> without_each_row(const std::string& text, const std::shared_ptr<const verified_assets>& models) {
    const auto map = map_in(text);
    folder_budget budget;
    const auto files = written(*map, models, budget);
    std::vector<lost_row> lost;
    for (std::size_t at = 0; at < files.size(); ++at) {
        if (files[at].name.kind != folder_kind::reach)
            continue;
        for (const auto line : split(files[at].text, '\n')) {
            if (!line.starts_with(R"(["in",)"))
                continue;
            const auto cells = canonical_items(line);
            const bool floor = cells[3] == R"("patch")" && cells[4] != R"("exterior")";
            if (!floor && cells[3] != R"("record")")
                continue;
            CAPTURE(line);
            auto name = "record " + canonical_decoded(cells[4]);
            if (floor) {
                const auto slot = canonical_items(cells[5]);
                name = "patch " + canonical_decoded(slot[0]) + "/" + std::string(canonical_inside(slot[1])) + "/" +
                       std::string(canonical_inside(slot[2]));
            }
            const auto& row = lost.emplace_back(lost_row{
                std::move(name), floor, {number(cells[1]), number(cells[2])}, {number(cells[6]), number(cells[7])}});
            auto fewer = files;
            fewer[at].text = changed(files[at].text, {std::string(line) + "\n", ""});
            // The start page names the shorter page, as a writer that loses the row would do it.
            auto& start = fewer.back().text;
            start = changed(start, {reference(files[at].text), reference(fewer[at].text)});
            const auto answer = check_folder_links(*map, fewer, models, budget);
            const auto* failure = std::get_if<check_failure>(&answer);
            REQUIRE(failure != nullptr);
            const auto gap = failure->gap.value_or(link_gap{});
            CHECK(failure->kind.view() == "box");
            CHECK(failure->name.view() == row.name);
            CHECK(gap.fault == row_fault::missing);
            CHECK(gap.square == row.square);
        }
    }
    return lost;
}

/// The pages with the settings and the pieces that they were made from.
std::vector<written_file> whole_folder(const map_copy& folder, const std::vector<written_file>& pages) {
    auto files = pages;
    files.push_back({{folder_kind::settings}, folder.read("map.json")});
    for (std::int32_t x = -4; x <= 4; ++x)
        for (std::int32_t z = -4; z <= 4; ++z)
            for (const auto kind : {folder_kind::things, folder_kind::ground, folder_kind::plants}) {
                const folder_file name{kind, {x, z}, kind == folder_kind::plants ? 1 : 0};
                if (const auto path = folder_path(name).value_or(""); std::filesystem::exists(folder.path(path)))
                    files.push_back({name, folder.read(path)});
            }
    return files;
}

} // namespace

TEST_SUITE_BEGIN("map_folder_links");

TEST_CASE("the names of each small map that C# has written agree with its pages") {
    const auto text = read_bytes("fixtures/map/folder-names.tsv");
    const auto lines = split(text, '\n');
    const auto first = std::ranges::find_if(lines, [](std::string_view line) { return line.starts_with("case\t"); });
    const std::vector<std::string> plain(lines.begin(), first);
    const map_copy folder("yard");
    const auto models = models_of("yard");
    std::size_t agreed = 0, refused = 0, twice = 0, never_open = 0;
    for (auto line = first; line != lines.end() && !line->empty();) {
        const auto cells = split(*line, '\t');
        CAPTURE(cells[1]);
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
        const auto pages = pages_of(folder.path(""), models);
        const auto* made = std::get_if<std::vector<written_file>>(&pages);
        if (made == nullptr) {
            // The trace says whether C# opens the map of format 9 and which name the pages do not find.
            if (cells[2] != "saved") {
                ++never_open;
                continue;
            }
            folder_budget budget;
            conversion::conversion_memory memory(budget);
            if (!cells.back().starts_with("no ")) {
                ++twice;
                CHECK_THROWS_AS(static_cast<void>(names_of(*map_in(whole_map(views)), models, budget, memory)),
                                refusal_error);
                continue;
            }
            ++refused;
            const auto links = names_of(*map_in(whole_map(views)), models, budget, memory);
            std::set<std::string> dead;
            for (const auto& row : links->missing.names)
                dead.insert("no " + std::string(name_of(row.target)) + " " + row.target_name);
            CHECK(dead == std::set<std::string>{std::string(cells.back())});
            continue;
        }
        const auto files = whole_folder(folder, *made);
        folder_budget budget;
        conversion::conversion_memory memory(budget);
        const auto map = map_in(whole_map(views));
        const auto links = names_of(*map, models, budget, memory);
        check::folder_places places(memory);
        read_places(*map, *links, files, models, places, memory, budget);
        check_report report;
        const auto failure = places.compare(*links, report);
        CHECK(report.ways.sum() == links->links.size());
        const auto wrong = failure.value_or(check_failure{});
        CAPTURE(wrong.kind.view());
        CAPTURE(wrong.name.view());
        CAPTURE(wrong.target.value_or(check_target{}).name.view());
        CHECK_FALSE(failure.has_value());
        ++agreed;
    }
    CHECK(agreed > 40);
    CHECK(refused > 15);
    CHECK(twice > 2);
    CHECK(never_open > 10);
}

TEST_CASE("the pages say every name of a map that crosses a square, and no other one") {
    // The post reaches over squares on all sides of its own, so some of its rows have others all around them.
    linked_map map(changed(far_hut(), {R"("id":"post","kind":"item","x":-2,"z":-2,"y":0,"yaw":0,"scale":1,)",
                                       R"("id":"post","kind":"item","x":-2,"z":-2,"y":0,"yaw":0,"scale":900,)"}));
    check_report report;
    const auto failure = map.compared(report);
    CAPTURE(failure.value_or(check_failure{}).kind.view());
    CAPTURE(failure.value_or(check_failure{}).name.view());
    CHECK_FALSE(failure.has_value());
    CHECK(report.names.different == 0);
    CHECK(report.names.equal > 0);
    for (const auto kind : {check_kind::link, check_kind::back_link, check_kind::box}) {
        CAPTURE(name_of(kind));
        CHECK(report.of(kind).equal > 0);
        CHECK(report.of(kind).different == 0);
    }
}

/// Yard with a pond two squares away that lies under a room, with an anchor for the room.
std::string far_pond(std::string_view room, std::string_view floor, std::string_view slot) {
    const auto body = R"({"id":"far-pond","surfaceY":-3,"medium":"bath/water","renderMaterial":"pool-material",)"
                      R"("domain":{"frame":{"cellUnitMetres":{"numerator":1,"denominator":1},)"
                      R"("heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"NegativeZ",)"
                      R"("datum":"WorldY0"},"rects":[{"minX":"140","minZ":"2","maxX":"141","maxZ":"3"}],"rings":[]},)"
                      R"("covers":[{"id":")" +
                      std::string(room) + R"(","anchor":{"surfaceId":")" + std::string(floor) + R"(","slotX":")" +
                      std::string(slot) + R"(","slotZ":"0"}}]})";
    return with_rows(yard(), {"bodies", body});
}

TEST_CASE("the walls and models of the border map agree with its pages") {
    const auto text = read_bytes("fixtures/map/folder-border.tsv");
    const auto deck = read_bytes("fixtures/map/maps/yard/assets/deck-support");
    const auto manifest = read_bytes("fixtures/map/maps/yard/assets/manifest");
    // The model of a deck may leave a beam on a floor of the map, far away from the deck.
    for (const std::string_view floor : {"", "pier", "raft"}) {
        CAPTURE(floor);
        const auto own = floor.empty() ? deck : deck_with_beam(floor);
        const auto models = yard_models_with({{"assets/deck-support", own}});
        const auto listed = hash_of(changed(manifest, {hash_of(deck), hash_of(own)}));
        // The mask of the map stands beside its plants, and a conversion puts it to the stage that brings its floor.
        const auto rows = changed(changed(text, {hash_of(manifest), listed}),
                                  {"thing\t0\t-1\tplantMask\t{\"layer\":1,\"id\":\"far-mask\"",
                                   "thing\t-1\t-1\tplantMask\t{\"layer\":1,\"id\":\"far-mask\""});
        const auto lines = split(rows, '\n');
        const auto map = map_in(whole_map(lines));
        const map_copy folder("yard");
        write_rows(folder, lines);
        const auto pages = pages_of(folder.path(""), models);
        REQUIRE(std::holds_alternative<std::vector<written_file>>(pages));
        folder_budget budget;
        const auto answer =
            check_folder_links(*map, whole_folder(folder, std::get<std::vector<written_file>>(pages)), models, budget);
        if (const auto* wrong = std::get_if<check_failure>(&answer)) {
            CAPTURE(wrong->kind.view());
            CAPTURE(wrong->name.view());
            CAPTURE(wrong->target.value_or(check_target{}).name.view());
            CAPTURE(wrong->gap.has_value() ? static_cast<int>(wrong->gap->fault) : -1);
            FAIL_CHECK("the pages do not agree");
            continue;
        }
        CHECK(std::get<check_report>(answer).of(check_kind::box).equal > 20);
    }
}

TEST_CASE("a thing that only one of the two maps has is no agreement") {
    linked_map map(far_hut());
    conversion::conversion_memory memory(map.budget());
    check::folder_places nothing(memory);
    check_report empty;
    const auto lost = nothing.compare(map.links(), empty).value_or(check_failure{});
    CHECK(lost.gap.value_or(link_gap{}).fault == row_fault::lost_thing);
    CHECK(empty.sum().equal == 0);

    map.places().add_row(thing_list::marker, R"({"id":"nobody"})", {0, 0});
    check_report more;
    const auto added = map.compared(more).value_or(check_failure{});
    CHECK(added.gap.value_or(link_gap{}).fault == row_fault::new_thing);
    CHECK(added.name.view() == "marker nobody");
}

TEST_CASE("each member of a row in a reach page counts, and each row once") {
    struct wrong_row {
        std::string_view id;
        void (*change)(reach_entry& row);
    };
    for (const auto& row : {
             wrong_row{R"("b/roof")", [](reach_entry& entry) { entry.owner.x += 5; }},
             wrong_row{R"("b/roof")", [](reach_entry& entry) { entry.square.z -= 9; }},
             wrong_row{R"("exterior-domain")", [](reach_entry& entry) { entry.anchor = R"(["ledge","0","0"])"; }},
             wrong_row{R"("exterior")", [](reach_entry& entry) { entry.anchor = R"(["ledge","0","0"])"; }},
             wrong_row{R"("exterior")", [](reach_entry& entry) { entry.id = R"("ledge")"; }},
             wrong_row{R"("b/roof")", [](reach_entry&) {}},
         }) {
        CAPTURE(row.id);
        linked_map map(far_hut());
        reach_page one;
        for (const auto& page : map.pages())
            for (const auto& entry : page.things)
                if (entry.id == row.id && one.things.empty())
                    one.things.push_back(entry);
        REQUIRE_FALSE(one.things.empty());
        row.change(one.things.front());
        map.places().add_reach(one);
        check_report report;
        const auto failure = map.compared(report).value_or(check_failure{});
        CHECK(failure.kind.view() == "box");
        CHECK(failure.gap.value_or(link_gap{}).fault == row_fault::spare);
        CHECK(report.of(check_kind::box).different == 1);
    }
}

TEST_CASE("a record or a floor of a square without one of its rows is refused") {
    const auto yard_rows = without_each_row(yard(), models_of("yard"));
    std::size_t floors = 0, own = 0;
    for (const auto& row : yard_rows) {
        floors += row.floor ? 1 : 0;
        own += row.square == row.home ? 1 : 0;
    }
    CHECK(yard_rows.size() == 5 + floors);
    CHECK(floors == 18);
    CHECK(own == 5);
}

TEST_CASE("a wall has its row in every square that it touches, also where no ground lies") {
    // Both lines of the wall stand beside the ground of their floor, and another floor stores the wall.
    const auto beside = canonical_line(read_bytes("fixtures/map/window-oracle/solid/seed-unread-moved-wall.json"));
    const auto corner =
        changed(beside, {R"("transform":{"x":-130,"y":0,"z":19,)", R"("transform":{"x":-74.5,"y":0,"z":81,)"});
    struct wall_over {
        const std::string& map;
        std::vector<square_place> squares;
    };
    for (const auto& [map, squares] :
         {wall_over{beside, {{8, 0}}}, wall_over{corner, {{8, 0}, {9, 0}, {8, 1}, {9, 1}}}}) {
        CAPTURE(squares.size());
        std::vector<square_place> found;
        for (const auto& row : without_each_row(map, models_named_by(map, "shore")))
            if (row.name == "record wall-2-0")
                found.push_back(row.square);
        CHECK(found == squares);
    }
}

TEST_CASE("a row of a floor with another mark or another box is refused") {
    const auto map = map_in(yard());
    const auto models = models_of("yard");
    folder_budget budget;
    const auto files = written(*map, models, budget);
    const folder_file name{folder_kind::reach, {0, 0}};
    const auto page = std::ranges::find(files, name, &written_file::name);
    REQUIRE(page != files.end());
    struct wrong_row {
        std::string_view row;
        std::string_view floor;
        row_fault fault;
    };
    for (const auto& [row, floor, fault] :
         {wrong_row{R"(["in",0,0,"patch","b/ceiling",)", "patch b/ceiling/0/0", row_fault::spare},
          wrong_row{R"(["in",0,0,"patch","ledge",)", "patch ledge/-1/0", row_fault::spare},
          wrong_row{R"(["in",0,0,"patch","b/ceiling",)", "patch b/ceiling/0/0", row_fault::other_box},
          wrong_row{R"(["in",0,0,"patch","ledge",)", "patch ledge/-1/0", row_fault::other_box}}) {
        CAPTURE(floor);
        CAPTURE(static_cast<int>(fault));
        const auto from = page->text.find(row);
        REQUIRE(from != std::string::npos);
        const auto line = page->text.substr(from, page->text.find('\n', from) - from);
        constexpr std::string_view mark = R"(,"turned"])";
        auto other = line.ends_with(mark) ? line.substr(0, line.size() - mark.size()) + "]"
                                          : line.substr(0, line.size() - 1) + std::string(mark);
        if (fault == row_fault::other_box) {
            const std::string upper(canonical_items(line).at(11));
            other = changed(line, {"," + upper + ",\"", "," + std::to_string(number(upper) + 1) + ",\""});
        }
        auto wrong = files;
        auto& text = wrong[static_cast<std::size_t>(page - files.begin())].text;
        text = changed(page->text, {line, other});
        auto& start = wrong.back().text;
        start = changed(start, {reference(page->text), reference(text)});
        const auto answer = check_folder_links(*map, wrong, models, budget);
        const auto* failure = std::get_if<check_failure>(&answer);
        REQUIRE(failure != nullptr);
        CHECK(failure->name.view() == floor);
        CHECK(failure->gap.value_or(link_gap{}).fault == fault);
    }
}

TEST_CASE("the floors of a plant layer and the room of a storey count behind a border") {
    struct far_row {
        text_change change;
        std::string_view row;
    };
    for (const auto& far : {
             far_row{{R"({"surfaceId":"ledge","ordinal":0})",
                      R"({"surfaceId":"ledge","ordinal":0},{"surfaceId":"bath/pool-floor","ordinal":1})"},
                     R"(["ref",-1,-1,"surface","bath/pool-floor",0,-1])"},
             far_row{{R"("rects":[{"minX":"0","minZ":"0","maxX":"4","maxZ":"4"}])",
                      R"("rects":[{"minX":"0","minZ":"0","maxX":"90","maxZ":"4"}])"},
                     R"(["in",1,-1,"record","b/room-domain",)"},
         }) {
        CAPTURE(far.row);
        const auto map = map_in(with_floor_digests(changed(yard(), far.change)));
        const auto models = models_of("yard");
        folder_budget budget;
        const auto files = written(*map, models, budget);
        CHECK(std::ranges::any_of(files, [&](const written_file& file) {
            return file.name.kind == folder_kind::reach && file.text.find(far.row) != std::string::npos;
        }));
        CHECK(std::holds_alternative<check_report>(check_folder_links(*map, files, models, budget)));
    }
}

TEST_CASE("an anchor leads to a room only when its floor stands where the room stands") {
    struct cover {
        std::string_view room;
        std::string_view floor;
        std::string_view slot;
        /// Whether a page has to say where the room itself is.
        bool own_row;
    };
    for (const auto& row : {
             cover{"a/room", "exterior", "0", true},
             cover{"a/room", "a/ceiling", "0", false},
             cover{"a/room", "prefab/a/Surface/deck%2Fdeck-support%2Ffloor", "0", false},
             cover{"a/room", "prefab/a/Surface/deck%2Fdeck-support%2Ffloor", "7", false},
             cover{"exterior", "exterior", "0", false},
             cover{"exterior", "exterior", "1", true},
         }) {
        CAPTURE(row.room);
        CAPTURE(row.floor);
        CAPTURE(row.slot);
        const auto map = map_in(far_pond(row.room, row.floor, row.slot));
        const auto models = models_of("yard");
        folder_budget budget;
        const auto files = written(*map, models, budget);
        const auto answer = check_folder_links(*map, files, models, budget);
        const auto wrong = std::holds_alternative<check_failure>(answer) ? std::get<check_failure>(answer).gap
                                                                         : std::optional<link_gap>();
        CAPTURE(wrong.has_value() && wrong->fault == row_fault::missing);
        CAPTURE(wrong ? wrong->target_name : std::string());
        CHECK(std::holds_alternative<check_report>(answer));
        const auto says = std::ranges::any_of(files, [&](const written_file& file) {
            const auto name = R"(["ref",2,-1,"record",")" + std::string(row.room) + "\"";
            return file.name.kind == folder_kind::reach && file.text.find(name) != std::string::npos;
        });
        CHECK(says == row.own_row);
    }
}

/// Yard with two links between the same rooms. Their opening lies two squares beside both rooms. The first link names a
/// prism too, which gives it no place, and the second one a wall of a room.
std::string far_links() {
    auto map = yard();
    const std::string near_floor = R"("anchor":{"surfaceId":"cave-floor","slotX":"0","slotZ":"0"}})";
    const std::string far_floor = R"("anchor":{"surfaceId":"cave-floor","slotX":"2","slotZ":"0"}})";
    const auto rooms = R"("upperSpace":{"id":"village-cave",)" + near_floor + R"(,"lowerSpace":{"id":"exterior",)" +
                       R"("anchor":{"surfaceId":"exterior","slotX":"0","slotZ":"0"}},)" +
                       R"("openings":[{"id":"far-opening",)" + far_floor + R"(],"portals":[],"geometryOwners":[)";
    const auto far_link =
        R"({"type":"link","id":"far-link",)" + rooms +
        R"({"id":"bath/pool-domain","anchor":{"surfaceId":"bath/pool-floor","slotX":"0","slotZ":"0"}}]},)";
    const auto wall_link =
        R"({"type":"link","id":"wall-link",)" + rooms + R"({"id":"village-cave-east",)" + near_floor + "]}";
    constexpr std::string_view opening = R"({"type":"opening","id":"far-opening",)"
                                         R"("patch":{"surfaceId":"cave-floor","slotX":"2","slotZ":"0"},)"
                                         R"("slotCells":[1316]},)";
    const auto links = R"("links":[{"id":"far-link",)" + near_floor + R"(,{"id":"wall-link",)" + far_floor + "]";

    constexpr std::string_view none = R"("links":[])", list = R"("records":[)";
    const auto floor = map.find(R"({"key":{"surfaceId":"cave-floor",)"), rows = map.find(list, floor) + list.size();
    const auto next = map.find(R"({"key":{)", rows), cave = map.find(none, rows);
    const auto exterior = map.find(none, map.find(R"({"type":"space","id":"exterior",)", next));
    REQUIRE(exterior != std::string::npos);
    const auto far_patch = changed(map.substr(floor, rows - floor), {R"("slotX":"0")", R"("slotX":"2")"}) +
                           std::string(opening) + wall_link;
    map.replace(exterior, none.size(), links);
    map.insert(next, far_patch + "]},");
    map.replace(cave, none.size(), links);
    map.insert(rows, far_link);
    return map;
}

TEST_CASE("a link stands beside everything that it names") {
    const auto map = map_in(with_floor_digests(far_links()));
    const auto lease = map->lease();
    std::vector<ground_surface> surfaces;
    for (const auto& surface : lease.picture().surfaces)
        surfaces.push_back(surface.ground);
    const resident_records records(lease.picture().root->patches(), surfaces);
    const auto patches = records.patches();
    const auto far = std::ranges::find_if(
        patches, [](const surface_patch* patch) { return patch->data().key == patch_key_view{"cave-floor", 2, 0}; });
    REQUIRE(far != patches.end());
    const auto beside = incident_rows(records)[static_cast<std::size_t>(far - patches.begin())];
    REQUIRE(beside.size() == 1);
    CHECK(records.rows()[beside.front()].record->id == "far-link");

    folder_budget budget;
    const auto answer = convert_folder(*map, models_of("yard"), budget);
    const auto failure =
        std::holds_alternative<convert_failure>(answer) ? std::get<convert_failure>(answer) : convert_failure{};
    CAPTURE(static_cast<int>(failure.fault));
    CAPTURE(failure.kind.view());
    CAPTURE(failure.name());
    REQUIRE(std::holds_alternative<converted_folder>(answer));
    const auto& files = std::get<converted_folder>(answer).files;
    const auto page = std::ranges::find(files, folder_file{folder_kind::reach, {0, -1}}, &written_file::name);
    REQUIRE(page != files.end());
    CAPTURE(page->text);
    for (const std::string_view row :
         {R"(["in",2,-1,"record","far-link",["cave-floor","0","0"],0,-1,16400,-2100,16500,-2000,)",
          R"(["in",0,-1,"record","wall-link",["cave-floor","2","0"],2,-1,4000,-2400,16500,-2000,)",
          R"(["in",1,-1,"record","wall-link",["cave-floor","2","0"],2,-1,4000,-2400,16500,-2000,)"})
        CHECK(page->text.find(row) != std::string::npos);
}

/// Yard where no object that stands has the model `item` any more, so that only the files of two buildings name it.
std::string model_in_files_alone() {
    auto map = yard();
    constexpr std::string_view used = R"("assetId":"item"})", other = R"("assetId":"roof"})";
    for (auto at = map.find(used); at != std::string::npos; at = map.find(used, at))
        map.replace(at, used.size(), other);
    constexpr std::string_view removal = R"({"type":"Remove","child":{"kind":"Light","key":"lamp"}})";
    return changed(
        std::move(map),
        {removal,
         std::string(removal) + R"(,{"type":"Placement","child":{"kind":"Placement","key":"item"},"assetId":"roof"})"});
}

TEST_CASE("a page names what nothing else on the pages leads to") {
    struct lonely {
        std::string_view assets;
        std::string map;
        folder_file page;
        /// The rows that only this map needs.
        std::vector<std::string_view> rows;
    };
    const auto moved = [](std::string map, std::string_view x) {
        const auto from = "\"originX\":" + std::string(x), to = std::string(R"("originX":-100)");
        for (auto at = map.find(from); at != std::string::npos; at = map.find(from, at))
            map.replace(at, from.size(), to);
        return map;
    };
    const auto shore = canonical_line(read_bytes("fixtures/map/maps/shore/whole.json"));
    constexpr folder_file region{folder_kind::region, {-1, -1}}, reach{folder_kind::reach, {-1, -1}};
    const std::array maps{
        // Plants two squares away from their floor, which stands in a square of its own.
        lonely{"yard", moved(yard(), "-4"), reach, {R"(["ref",-2,-1,"surface","ledge",-1,-1])"}},
        // Plants on a floor of map.json, in a square where nothing else is.
        lonely{"shore", moved(shore, "-6"), region, {R"({"square":{"x":-2,"z":-1)"}},
        lonely{"yard", model_in_files_alone(), {folder_kind::models}, {R"(["asset","item",)"}},
    };
    for (const auto& row : maps) {
        CAPTURE(row.rows.front());
        const auto map = map_in(row.map);
        folder_budget budget;
        const auto answer = convert_folder(*map, models_of(row.assets), budget);
        const auto failure =
            std::holds_alternative<convert_failure>(answer) ? std::get<convert_failure>(answer) : convert_failure{};
        CAPTURE(static_cast<int>(failure.fault));
        CAPTURE(failure.kind.view());
        CAPTURE(failure.name());
        REQUIRE(std::holds_alternative<converted_folder>(answer));
        const auto& files = std::get<converted_folder>(answer).files;
        const auto page = std::ranges::find(files, row.page, &written_file::name);
        REQUIRE(page != files.end());
        CAPTURE(page->text);
        for (const auto text : row.rows)
            CHECK(page->text.find(text) != std::string::npos);
    }
}

TEST_CASE("a page that does not lead to a name, or a name that is new, makes the check fail") {
    using enum check_kind;
    struct wrong {
        std::string_view kind;
        std::string_view name;
        check_target target;
        void (*change)(linked_map& map);
        row_fault fault = row_fault::missing;
        square_place square{0, -1};
        square_place other_square{3, 2};
    };
    const std::array rows{
        wrong{"link",
              "nothing",
              {"record", "a/room"},
              [](linked_map& map) {
                  for (auto& link : map.links().links)
                      if (link.target == link_name{record, "a/room"})
                          link.home.reset();
              },
              row_fault::spare},
        wrong{"link",
              "placement post",
              {"record", "a/room"},
              [](linked_map& map) {
                  const link_name post{placement, "post"};
                  map.links().links.push_back({post, post, {record, "a/room"}, link_name{instance, "a"}, false});
              },
              row_fault::missing,
              {-1, -1}},
        wrong{"backLink",
              "roofLink canopy",
              {"record", "a/room"},
              [](linked_map& map) {
                  const link_name thing{roof_link, "canopy"};
                  map.links().homes.insert_or_assign(thing, link_name{instance, "b"});
                  map.links().backs.push_back({thing, {record, "a/room"}});
              },
              row_fault::missing,
              {3, 2},
              {0, -1}},
        wrong{
            "box",
            "placement post",
            {},
            [](linked_map& map) { map.links().boxes.push_back({{placement, "post"}, scene_box{-3, 0, -3, 65, 1, 3}}); },
            row_fault::missing,
            {0, -1},
            {-1, -1}},
        wrong{"box",
              "placement b/roof",
              {},
              [](linked_map& map) {
                  std::erase_if(map.links().boxes,
                                [](const linked_box& box) { return box.row == link_name{placement, "b/roof"}; });
              },
              row_fault::spare,
              {0, 0},
              {0, -1}},
        wrong{"box",
              "placement b/roof",
              {},
              [](linked_map& map) {
                  for (auto& [row, area, borders, turned] : map.links().boxes)
                      if (row == link_name{placement, "b/roof"})
                          std::get<scene_box>(area).max_x += 0.01;
              },
              row_fault::other_box,
              {0, 0},
              {0, -1}},
        wrong{"surface",
              "surface post/deck-support/floor",
              {"placement", "post"},
              [](linked_map& map) {
                  map.links().homes.emplace(link_name{surface, "post/deck-support/floor"},
                                            link_name{placement, "post"});
              },
              row_fault::lost_thing,
              {},
              {}},
        // A chunk on the far side of a border needs the rows of its layer there.
        wrong{"link",
              "plantLayer moss",
              {"surface", "ledge"},
              [](linked_map& map) { map.places().add_chunk("moss", {9, 9}); },
              row_fault::missing,
              {9, 9},
              {-1, -1}},
        wrong{"asset",
              "asset deck",
              {},
              [](linked_map& map) { map.links().models.erase(link_name{asset, "deck"}); },
              row_fault::spare,
              {},
              {}},
        wrong{"prefab",
              "prefab nobody",
              {},
              [](linked_map& map) { map.links().models.insert(link_name{prefab, "nobody"}); },
              row_fault::missing,
              {},
              {}},
        // One of two equal names leaves every page as it was.
        wrong{"name",
              "count",
              {},
              [](linked_map& map) {
                  auto& links = map.links().links;
                  const auto twice = std::ranges::find_if(links, [](const map_link& link) {
                      return link.row == link_name{plant_layer, "moss"} && link.target == link_name{surface, "ledge"};
                  });
                  if (twice != links.end())
                      links.erase(twice);
              }},
        // Four billion squares, of which the pages have none.
        wrong{
            "plantReach",
            "placement post",
            {},
            [](linked_map& map) { map.links().plants.push_back({1, {placement, "post"}, {-1e7, -1e7, 1e7, 1e7}, {}}); },
            row_fault::missing,
            {-32768, -32768},
            {-1, -1}},
        wrong{"region",
              "nothing",
              {},
              [](linked_map& map) { map.places().add_entry({9, 9}); },
              row_fault::spare,
              {9, 9},
              {9, 9}},
        wrong{"name",
              "record",
              {"record", "lattice only in the walk"},
              [](linked_map& map) { map.links().unknown = check_target{"record", "lattice only in the walk"}; }},
    };
    for (const auto& row : rows) {
        CAPTURE(row.kind);
        linked_map map(far_hut());
        row.change(map);
        check_report report;
        const auto failure = map.compared(report);
        REQUIRE(failure.has_value());
        const auto wrong_page = failure.value_or(check_failure{});
        CHECK(wrong_page.kind.view() == row.kind);
        CHECK(wrong_page.name.view() == row.name);
        const auto target = wrong_page.target.value_or(check_target{});
        CHECK(target.kind.view() == row.target.kind.view());
        CHECK(target.name.view() == row.target.name.view());
        // A name that only one of the two lists has stands on no page.
        REQUIRE(wrong_page.gap.has_value() == (row.kind != "name"));
        if (const auto& gap = wrong_page.gap) {
            CAPTURE(gap->square.x);
            CAPTURE(gap->square.z);
            CHECK(gap->fault == row.fault);
            CHECK(gap->square == row.square);
            CHECK(gap->other_square == row.other_square);
        }
    }
}

TEST_CASE("all names without a target come at once, with their rows and squares") {
    std::string markers;
    constexpr std::size_t many = 105;
    for (std::size_t at = 0; at < many; ++at)
        markers.append(at == 0 ? "" : ",").append(marker("lost-" + std::to_string(1000 + at), "nowhere"));
    auto text = with_rows(yard(), {"markers", markers});
    text = with_rows(std::move(text),
                     {"exceptionMasks", R"({"id":"added","owner":{"scope":"World","kind":"Placement","id":"gone"},)"
                                        R"("support":{"kind":"Surface","surfaceId":"ledge"},"kind":"Solid",)"
                                        R"("footprint":{"minX":-1,"minZ":-1,"maxX":1,"maxZ":1}})"});
    folder_budget budget;
    const auto answer = convert_folder(*map_in(text), models_of("yard"), budget);
    const auto* failure = std::get_if<convert_failure>(&answer);
    REQUIRE(failure != nullptr);
    CHECK(failure->fault == convert_fault::missing_target);
    REQUIRE(failure->missing != nullptr);
    const auto& missing = *failure->missing;
    REQUIRE(missing.names.size() == many + 1);
    const auto& first = missing.names.front();
    CHECK(first.row == check_kind::marker);
    CHECK(first.name == "lost-1000");
    CHECK(first.target == check_kind::record);
    CHECK(first.target_name == "nowhere");
    CHECK(first.square == square_place{1, -1});
    const auto number_of = [&](check_kind row, check_kind target) {
        const auto found = std::ranges::find_if(missing.kinds, [&](const missing_count& count) {
            return count.row == row && count.target == target && !count.inside;
        });
        return found == missing.kinds.end() ? 0 : found->number;
    };
    CHECK(number_of(check_kind::marker, check_kind::record) == many);
    CHECK(number_of(check_kind::plant_mask, check_kind::placement) == 1);
    CHECK(budget.used() == 0);
}

TEST_CASE("models and buildings that are not there come with all other names without a target") {
    const auto storey = [](std::string_view id, std::string_view building) {
        return R"({"payloadVersion":1,"id":")" + std::string(id) + R"(","name":"Top","instanceId":")" +
               std::string(building) + "\"}";
    };
    const auto object = [](std::string_view id, std::string_view asset) {
        return R"({"id":")" + std::string(id) + R"(","kind":"item","x":70,"z":-3,"y":0,"yaw":0,"scale":1,"tags":[],)" +
               R"("assetId":")" + std::string(asset) + "\"}";
    };
    // A removal keeps the change that it takes the place of.
    const auto kept = [](std::string_view key, const std::string& change) {
        const auto child = R"("child":{"kind":"Placement","key":")" + std::string(key) + "\"}";
        return R"({"type":"Remove",)" + child + R"(,"previous":{)" + child + "," + change + "}}";
    };
    const auto furniture = [](std::string_view key, std::string_view asset) {
        const std::string name(key);
        return R"({"type":"Placement","key":{"kind":"Placement","key":")" + name + R"("},"value":{"id":")" + name +
               R"(","kind":"item","x":2.5,"z":-2.5,"y":0,"yaw":0,"scale":1,"tags":[],"assetId":")" +
               std::string(asset) +
               R"("},"localTransform":{"position":{"x":0,"y":0,"z":0},"yawRadians":0,"scale":1},"references":[]})";
    };
    struct scenario {
        bool models;
        std::vector<std::string> names;
    };
    // Without its models format 9 stops before it has seen anything, and with them it knows every name.
    constexpr std::string_view ground = R"({"key":{"surfaceId":"b/ceiling",)";
    for (const auto& row : {
             scenario{true,
                      {"attachment left Light no-lamp: resource no-lamp", "instance a: asset no-chair",
                       "instance a: asset no-door", "instance a: asset no-roof", "instance a: asset no-sofa",
                       "instance tower: prefab no-tower", "marker lost: record nowhere",
                       "patch no-floor/0/0: surface no-floor", "placement left: asset no-model",
                       "placement right: asset no-other", "plantLayer moss: asset no-tree",
                       "plantLayer moss: material no-soil", "storey low: instance nobody",
                       "storey top: instance no-one"}},
             scenario{false,
                      {"marker lost: record nowhere", "storey low: instance nobody", "storey top: instance no-one"}},
         }) {
        CAPTURE(row.models);
        auto text = with_rows(yard(), {"markers", marker("lost", "nowhere")});
        text = with_rows(std::move(text), {"storeys", storey("low", "nobody") + "," + storey("top", "no-one")});
        if (row.models) {
            text = with_rows(std::move(text),
                             {"placements", object("left", "no-model") + "," + object("right", "no-other")});
            text = changed(std::move(text),
                           {R"("id":"tower","resourceId":"tower")", R"("id":"tower","resourceId":"no-tower")"});
            constexpr std::string_view removal = R"({"type":"Remove","child":{"kind":"Light","key":"lamp"}})";
            text =
                changed(std::move(text),
                        {removal, std::string(removal) +
                                      R"(,{"type":"Placement","child":{"kind":"Placement",)"
                                      R"("key":"item"},"assetId":"no-chair"},)" +
                                      kept("doorway", R"("type":"Placement","assetId":"no-door")") + "," +
                                      kept("roof", R"("type":"Replace","value":)" + furniture("roof", "no-roof")) +
                                      "," + kept("sofa", R"("type":"Add","value":)" + furniture("sofa", "no-sofa"))});
            text = changed(std::move(text), {R"("clearanceRules":[])",
                                             R"("clearanceRules":[{"id":"rule","assetId":"no-tree","kind":"Door",)"
                                             R"("footprint":{"minX":0,"minZ":0,"maxX":1,"maxZ":1}}])"});
            text = with_rows(std::move(text), {"materials", R"({"id":2,"resourceId":"no-soil","kind":"Ordinary"})"});
            text = with_rows(std::move(text),
                             {"attachments", R"({"placementId":"left","resourceId":"no-lamp","resourceSha256":")" +
                                                 std::string(64, '0') + R"(","kind":"Light","children":[]})"});
            const auto patch = canonical_items(canonical_object(text).at("surfacePatches")).front();
            REQUIRE(patch.starts_with(ground));
            text = with_rows(std::move(text), {"surfacePatches", R"({"key":{"surfaceId":"no-floor",)" +
                                                                     std::string(patch.substr(ground.size()))});
        }
        folder_budget budget;
        const auto answer = convert_folder(*map_in(text), models_of("yard"), budget);
        const auto* failure = std::get_if<convert_failure>(&answer);
        REQUIRE(failure != nullptr);
        CHECK(failure->fault == convert_fault::missing_target);
        REQUIRE(failure->missing != nullptr);
        std::vector<std::string> names;
        // Only these lead to the given models. A person looks there first, and for all others in the map.
        const std::set<std::string_view> of_models{"asset", "material", "prefab", "resource"};
        for (const auto& name : failure->missing->names) {
            CAPTURE(name_of(name.target));
            CHECK(from_models(name.target) == of_models.contains(name_of(name.target)));
            names.push_back(std::string(name_of(name.row)) + " " + name.name + ": " +
                            std::string(name_of(name.target)) + " " + name.target_name);
        }
        std::ranges::sort(names);
        CHECK(names == row.names);
        CHECK(failure->missing->undecided == 0);
        CHECK(budget.used() == 0);
    }
}

/// Every member that holds a text or a list of texts, with the member that leads to it.
class text_members {
  public:
    /// The members of the type table, which C# writes. It holds the root of a map and the lists without a block.
    void add_type(std::size_t type, std::string_view holder) {
        if (!types_.insert(type).second)
            return;
        for (const auto& member : members_of(type))
            add_value(member.value, holder, member.name);
    }
    /// The members of a block, which has its own reader, as far as a map holds them.
    void add_block(const canonical_member& block, std::string_view holder) {
        const auto [name, value] = block;
        if (value.starts_with('{')) {
            const canonical_object object(value);
            for (const auto& member : object.members())
                add_block(member, name);
        } else if (value.starts_with('[')) {
            for (const auto item : canonical_items(value))
                add_block({name, item}, holder);
        } else if (value.starts_with('"') && !number(value)) {
            add(holder, name);
        }
    }
    [[nodiscard]] const std::set<std::string>& all() const noexcept { return all_; }

  private:
    void add(std::string_view holder, std::string_view name) {
        all_.insert(std::string(holder).append(".").append(name));
    }
    static bool number(std::string_view quoted) { return canonical_int64(canonical_inside(quoted)).has_value(); }
    void add_value(std::size_t value, std::string_view holder, std::string_view name) {
        const auto [form, reference] = value_at(value);
        switch (form) {
        case value_form::text:
        case value_form::patch_key:
            return add(holder, name);
        case value_form::optional:
        case value_form::list:
            return add_value(reference, holder, name);
        case value_form::object:
            return add_type(reference, name);
        case value_form::feature:
            for (const auto& choice : engine_features())
                add_type(choice.type, name);
            return;
        case value_form::shape:
            for (const auto& choice : shape_choices())
                add_type(choice.type, name);
            return;
        default:
            return;
        }
    }

    std::set<std::size_t> types_;
    std::set<std::string> all_;
};

TEST_CASE("each text in a map is known to be a name of something else or to be none") {
    // What a page has to lead to, or a model, one of its files, a material or the file of a building.
    const std::set<std::string> names{"anchor.surfaceId",
                                      "attachments.placementId",
                                      "attachments.resourceId",
                                      "bandBottom.id",
                                      "bandTop.id",
                                      "bodies.medium",
                                      "children.worldId",
                                      "clearanceRules.assetId",
                                      "compatibilityOrdinals.surfaceId",
                                      "covers.id",
                                      "first.surfaceId",
                                      "from.surfaceId",
                                      "fromSpace.id",
                                      "geometryOwners.id",
                                      "groups.id",
                                      "instances.resourceId",
                                      "interval.surfaceId",
                                      "key.surfaceId",
                                      "lattice.surfaceId",
                                      "links.id",
                                      "lower.surfaceId",
                                      "lowerChain.id",
                                      "lowerSpace.id",
                                      "materials.resourceId",
                                      "models.assetId",
                                      "nativeResourceTransforms.ownerId",
                                      "opening.id",
                                      "openings.id",
                                      "overrides.assetId",
                                      "owner.id",
                                      "parent.id",
                                      "parentSpace.anchor",
                                      "parentSpace.id",
                                      "patch.surfaceId",
                                      "placements.assetId",
                                      "record.id",
                                      "records.instanceId",
                                      "records.storeyId",
                                      "roof.id",
                                      "roofs.id",
                                      "rooms.id",
                                      "second.surfaceId",
                                      "sourcePatch.surfaceId",
                                      "space.id",
                                      "support.surfaceId",
                                      "supportBinding.spaceId",
                                      "supportBinding.surfaceId",
                                      "surfaces.paintTargetSurfaceId",
                                      "to.surfaceId",
                                      "toSpace.id",
                                      "transfers.instanceId",
                                      "upper.surfaceId",
                                      "upperChain.id",
                                      "upperSpace.id",
                                      "value.assetId",
                                      "vertex.surfaceId"};
    // Own names, names of layers inside of the settings, kinds, words for people, digests and packed numbers.
    const std::set<std::string> others{"attachments.kind",
                                       "attachments.resourceSha256",
                                       "binding.worldId",
                                       "bodies.id",
                                       "bodies.renderMaterial",
                                       "child.key",
                                       "child.kind",
                                       "children.sourceDigest",
                                       "chunks.density",
                                       "clearanceRules.id",
                                       "clearanceRules.kind",
                                       "clearanceRules.placementTag",
                                       "companionLayers.hostKinds",
                                       "companionLayers.hostLayer",
                                       "companionLayers.name",
                                       "entries.worldId",
                                       "exceptionMasks.id",
                                       "exceptionMasks.kind",
                                       "exclusions.layers",
                                       "exclusions.name",
                                       "features.name",
                                       "features.type",
                                       "frame.datum",
                                       "frame.rowDirection",
                                       "groups.kind",
                                       "groups.scope",
                                       "indoorSpan.domainTags",
                                       "indoorSpan.id",
                                       "instances.id",
                                       "instances.resourceSha256",
                                       "key.key",
                                       "key.kind",
                                       "kinds.id",
                                       "layers.id",
                                       "layers.rowDirection",
                                       "lights.id",
                                       "localChild.key",
                                       "localChild.kind",
                                       "map.$schema",
                                       "map.displayName",
                                       "map.id",
                                       "markers.heightMode",
                                       "markers.id",
                                       "markers.name",
                                       "markers.role",
                                       "markers.tags",
                                       "materials.kind",
                                       "media.key",
                                       "media.kind",
                                       "nativeAssets.id",
                                       "nativeAssets.path",
                                       "nativeAssets.sha256",
                                       "nativeResourceTransforms.kind",
                                       "nativeResourceTransforms.sourceDigest",
                                       "overrides.tags",
                                       "overrides.type",
                                       "owner.kind",
                                       "owner.scope",
                                       "placements.displayName",
                                       "placements.id",
                                       "placements.kind",
                                       "placements.tags",
                                       "playerSpawns.id",
                                       "playerSpawns.tags",
                                       "policy.id",
                                       "records.id",
                                       "records.type",
                                       "regions.name",
                                       "regions.tags",
                                       "roof.kind",
                                       "roof.scope",
                                       "roofGroups.id",
                                       "roofLinks.id",
                                       "roofs.kind",
                                       "roofs.scope",
                                       "rooms.kind",
                                       "rooms.scope",
                                       "scatterLayers.name",
                                       "scatterOverrides.layers",
                                       "scatterOverrides.name",
                                       "spawns.archetypeId",
                                       "spawns.id",
                                       "spawns.tags",
                                       "storeys.id",
                                       "storeys.name",
                                       "support.kind",
                                       "supportBinding.kind",
                                       "surfacePatches.cells",
                                       "surfacePatches.heights",
                                       "surfacePatches.presence",
                                       "surfaces.id",
                                       "surfaces.semanticSha256",
                                       "value.id",
                                       "value.kind",
                                       "value.name",
                                       "value.role",
                                       "value.tags",
                                       "value.type"};
    text_members found;
    found.add_type(type_named("MapDocument"), "map");
    for (const std::string_view name : {"yard", "shore", "rooms", "cave", "river", "stacked"}) {
        const auto text = canonical_line(read_bytes(std::filesystem::path("fixtures/map/maps") / name / "whole.json"));
        const canonical_object map(text);
        for (const std::string_view block :
             {"prefabs", "buildingIntent", "nativeResourceTransforms", "water", "foliage", "surfacePatches"})
            if (const auto value = map.find(block))
                found.add_block({block, *value}, "map");
    }
    for (const auto& member : found.all()) {
        CAPTURE(member);
        CHECK(names.contains(member) != others.contains(member));
    }
    CHECK(names.size() + others.size() == found.all().size());
}

TEST_CASE("a conversion without a list of models is refused") {
    folder_budget budget;
    const auto map = map_in(yard());
    const auto answer = convert_folder(*map, nullptr, budget);
    const auto failure =
        std::holds_alternative<convert_failure>(answer) ? std::get<convert_failure>(answer) : convert_failure{};
    CHECK(failure.fault == convert_fault::unreadable_source);
    CHECK(failure.kind.view() == "models");
    const auto checked = check_folder_links(*map, {}, nullptr, budget);
    CHECK(std::holds_alternative<check_failure>(checked));
    CHECK(budget.used() == 0);
}

TEST_CASE("rows that do nothing are carried over and counted") {
    const auto transform = [&](std::string_view kind, std::string_view owner, std::string_view x = "130",
                               std::string_view z = "70") {
        return R"({"kind":")" + std::string(kind) + R"(","ownerId":")" + std::string(owner) + R"(","transform":{"x":)" +
               std::string(x) + R"(,"y":1,"z":)" + std::string(z) + R"(,"yawRadians":0,"scale":1},"sourceDigest":")" +
               std::string(64, 'a') + "\"}";
    };
    auto text = with_rows(yard(), {"placements",
                                   R"({"id":"stage","kind":"deck","x":-70,"z":-3,"y":0,"yaw":0,"scale":1,"tags":[],)"
                                   R"("assetId":"deck"})"});
    text =
        with_rows(std::move(text), {"nativeResourceTransforms",
                                    transform("Light", "stage/glow-light/glow") + "," + transform("Marker", "nobody") +
                                        "," + transform("Marker", "nowhere", "63.99999999999999", "-1e-300") + "," +
                                        transform("Marker", "sign", "-70")});
    text = with_rows(std::move(text),
                     {"attachments", R"({"placementId":"gone","resourceId":"glow-light","resourceSha256":")" +
                                         std::string(64, 'b') + R"(","kind":"Light","children":[],"retired":true})"});
    const auto transfer = [](std::string_view kind, std::string_view id) {
        return R"({"instanceId":"gone","binding":{"child":{"kind":")" + std::string(kind) + R"(","key":")" +
               std::string(id) + R"("},"worldId":")" + std::string(id) +
               R"(","numericId":null,"removed":false},"retired":true})";
    };
    // The name of the marker is only kept, so its transform has no owner. The roof is one of an object that is gone.
    text = with_rows(std::move(text), {"transfers", transfer("Light", "spare") + "," + transfer("Marker", "sign") +
                                                        "," + transfer("Placement", "old-top")});
    text = with_rows(std::move(text), {"roofs", R"({"scope":"World","kind":"Placement","id":"old-top"})"});
    folder_budget budget;
    const auto answer = convert_folder(*map_in(text), models_of("yard"), budget);
    if (const auto* failure = std::get_if<convert_failure>(&answer)) {
        CAPTURE(static_cast<int>(failure->fault));
        CAPTURE(failure->kind.view());
        CAPTURE(failure->name());
        FAIL("the map did not convert");
    }
    const auto& folder = std::get<converted_folder>(answer);
    CHECK(folder.resting.transforms_inside == 1);
    CHECK(folder.resting.transforms_without_owner == 3);
    CHECK(folder.resting.transfers_without_building == 3);
    CHECK(folder.resting.roofs_without_object == 1);
    const auto square_of = [&](std::string_view row) {
        const auto file = std::ranges::find_if(folder.files, [&](const written_file& each) {
            return each.name.kind == folder_kind::things && each.text.find(row) != std::string::npos;
        });
        REQUIRE(file != folder.files.end());
        return file->name.place;
    };
    CHECK(square_of(R"("ownerId":"stage/glow-light/glow")") == square_place{-2, -1});
    CHECK(square_of(R"("ownerId":"nobody")") == square_place{2, 1});
    CHECK(square_of(R"("ownerId":"nowhere")") == square_place{0, -1});
    CHECK(square_of(R"("ownerId":"sign")") == square_place{-2, 1});
    CHECK(square_of(R"({"roof":{"scope":"World","kind":"Placement","id":"old-top"})") == square_place{0, 0});
    CHECK(square_of(R"({"attachment":{"placementId":"gone")") == square_place{0, 0});
    CHECK(square_of(R"({"transfer":{"instanceId":"gone")") == square_place{0, 0});
}

TEST_CASE("the marker of a building is compared in a map that has no list for markers") {
    auto text = canonical_line(read_bytes("fixtures/map/maps/rooms/whole.json"));
    REQUIRE(text.find("buildingIntent") == std::string::npos);
    constexpr std::string_view key = R"({"kind":"Marker","key":"sign"})", still = R"({"x":0,"y":0,"z":0})";
    text = with_rows(std::move(text), {"entries", R"({"child":)" + std::string(key) +
                                                      R"(,"worldId":"east/sign","numericId":null,"removed":false})"});
    text = with_rows(
        std::move(text),
        {"overrides", R"({"type":"Add","child":)" + std::string(key) + R"(,"value":{"type":"Marker","key":)" +
                          std::string(key) + R"(,"value":{"payloadVersion":1,"id":"sign","name":"Sign",)" +
                          R"("position":)" + std::string(still) +
                          R"(,"yawRadians":0,"role":"entrance","enabled":true,"tags":[]},"localTransform":)" +
                          R"({"position":)" + std::string(still) + R"(,"yawRadians":0,"scale":1},"references":[]}})"});
    folder_budget budget;
    const auto answer = convert_folder(*map_in(text), models_of("rooms"), budget);
    const auto* failure = std::get_if<convert_failure>(&answer);
    CAPTURE(failure == nullptr ? "" : std::string(failure->kind.view()) + " " + std::string(failure->name()));
    REQUIRE(failure == nullptr);
    CHECK(std::ranges::any_of(std::get<converted_folder>(answer).files, [](const written_file& file) {
        return file.name.kind == folder_kind::places && file.text.find(R"("east/sign")") != std::string::npos;
    }));
}

TEST_CASE("a transform that rests stands with the building that keeps its name, or at its own position") {
    // Both numbers of the first one are on this side of a border, and binary32 would put them on the other one.
    const auto row = [](std::string_view kind, std::string_view owner, std::string_view place) {
        return R"({"kind":")" + std::string(kind) + R"(","ownerId":")" + std::string(owner) + R"(","transform":{)" +
               std::string(place) + R"(,"yawRadians":0,"scale":1},"sourceDigest":")" + std::string(64, 'a') + "\"}";
    };
    const auto text = with_rows(
        yard(), {"nativeResourceTransforms", row("Marker", "nowhere", R"("x":63.99999999999999,"y":1,"z":-1e-300)") +
                                                 "," + row("Placement", "canopy/item", R"("x":300,"y":1,"z":300)")});
    folder_budget budget;
    const auto answer = convert_folder(*map_in(text), models_of("yard"), budget);
    if (const auto* failure = std::get_if<convert_failure>(&answer)) {
        CAPTURE(static_cast<int>(failure->fault));
        CAPTURE(failure->kind.view());
        CAPTURE(failure->name());
        FAIL("the map did not convert");
    }
    const auto& folder = std::get<converted_folder>(answer);
    CHECK(folder.resting.transforms_without_owner == 2);
    for (const std::string_view owner : {"nowhere", "canopy/item"}) {
        const auto named = R"("ownerId":")" + std::string(owner) + "\"";
        const auto file = std::ranges::find_if(folder.files, [&](const written_file& each) {
            return each.name.kind == folder_kind::things && each.text.find(named) != std::string::npos;
        });
        REQUIRE(file != folder.files.end());
        CHECK(file->name.place == square_place{0, -1});
    }
}

TEST_SUITE_END();
