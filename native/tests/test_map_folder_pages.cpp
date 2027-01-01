#include "map_folder_checks.hpp"
#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_areas.hpp"
#include "worlddata/map/folder_numbers.hpp"
#include "worlddata/map/folder_writing.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <filesystem>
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

} // namespace

TEST_SUITE_BEGIN("map_folder_pages");

TEST_CASE("the pieces of the public maps give every page byte for byte") {
    for (const std::string_view name : {"cave", "river", "rooms", "shore", "stacked", "yard"}) {
        CAPTURE(name);
        const auto folder = std::filesystem::path("fixtures/map/format-10") / name;
        const auto written = pages_of(folder, models_of(name));
        if (const auto* failure = std::get_if<folder_failure>(&written)) {
            FAIL_CHECK(describe(*failure));
            continue;
        }
        std::set<std::string, std::less<>> wanted{"world.jsonl"};
        for (const auto& entry : std::filesystem::directory_iterator(folder / "pages"))
            wanted.insert("pages/" + entry.path().filename().string());
        const auto& files = std::get<written_files>(written);
        CHECK(files.back().name == folder_file{folder_kind::world});
        for (const auto& file : files) {
            const auto path = folder_path(file.name).value_or("");
            CAPTURE(path);
            REQUIRE(wanted.erase(path) == 1);
            const auto text = read_bytes(folder / path);
            const auto made = split(file.text, '\n'), right = split(text, '\n');
            CHECK(made.size() == right.size());
            for (std::size_t line = 0; line < std::min(made.size(), right.size()); ++line)
                CHECK(made[line] == right[line]);
        }
        CHECK(wanted.empty());
    }
}

TEST_CASE("a name without a target is refused at the row that holds it") {
    struct lost_name {
        text_change change;
        named_thing row;
        named_thing target;
    };
    const map_copy yard("yard"), cave("cave");
    const auto check = [](const map_copy& copy, const std::shared_ptr<const verified_assets>& models,
                          std::string_view file, const lost_name& lost) {
        const auto& change = lost.change;
        CAPTURE(change.to);
        const auto before = copy.read(file);
        copy.write({file, changed(before, change)});
        const auto answer = pages_of(copy.path(""), models);
        copy.write({file, before});
        const auto& failure = refused(answer);
        CHECK(failure.fault == folder_fault::missing_target);
        CHECK(folder_path(failure.file) == file);
        const auto line = std::ranges::count(before.substr(0, before.find(change.from)), '\n') + 1;
        CHECK(failure.line == static_cast<std::uint64_t>(line));
        REQUIRE(failure.names);
        CHECK(failure.names->thing == lost.row);
        CHECK(failure.names->target == lost.target);
    };
    const auto models = models_of("yard");
    const named_thing crate{"placement", "crate"}, tower{"instance", "tower"};
    for (const lost_name& lost : {
             // An object, a building and what its changes put in the place of a child.
             lost_name{{R"("yaw":0,"scale":1,"tags":[],"supportBinding":{"kind":"Space","spaceId":"a/room")",
                        R"("yaw":0,"scale":1,"tags":[],"supportBinding":{"kind":"Space","spaceId":"a/loft")"},
                       crate,
                       {"record", "a/loft"}},
             {{R"("numericId":"116","assetId":"item")", R"("numericId":"116","assetId":"iten")"},
              crate,
              {"asset", "iten"}},
             {{R"("id":"tower","resourceId":"tower")", R"("id":"tower","resourceId":"spire")"},
              tower,
              {"prefab", "spire"}},
             {{R"("assetId":"roof"}])", R"("assetId":"reef"}])"}, tower, {"asset", "reef"}},
             // The attachment of the deck has taken its floor over, so the model brings no other one.
             {{R"("supportBinding":{"kind":"Surface","surfaceId":"prefab/b/Surface/deck%2Fdeck-support%2Ffloor")",
               R"("supportBinding":{"kind":"Surface","surfaceId":"b/deck/deck-support/floor")"},
              {"placement", "b/item"},
              {"surface", "b/deck/deck-support/floor"}},
             // The owners of lights, rooms under roofs and the floors that others paint.
             {{R"("id":"sconce","owner":{"scope":"World","kind":"Placement","id":"a/roof")",
               R"("id":"sconce","owner":{"scope":"World","kind":"Placement","id":"a/reef")"},
              {"light", "sconce"},
              {"placement", "a/reef"}},
             {{R"("rooms":[{"scope":"World","kind":"Record","id":"a/room")",
               R"("rooms":[{"scope":"World","kind":"Record","id":"a/loft")"},
              {"roofGroup", "shared-huts"},
              {"record", "a/loft"}},
             {{R"("paintTargetSurfaceId":"exterior")", R"("paintTargetSurfaceId":"interior")"},
              {"surface", "b/paint"},
              {"surface", "interior"}},
             {{R"({"roof":{"scope":"World","kind":"Placement","id":"bath/roof")",
               R"({"roof":{"scope":"World","kind":"Placement","id":"bath/reef")"},
              {"roof", "bath/reef"},
              {"placement", "bath/reef"}},
             // The name of a removed building is kept, and nothing that lives has it.
             {{R"("roof":{"scope":"World","kind":"Placement","id":"bath/roof"},"rooms")",
               R"("roof":{"scope":"World","kind":"Placement","id":"canopy/roof"},"rooms")"},
              {"roofLink", "bath/roof-link"},
              {"placement", "canopy/roof"}},
             // A medium of map.json.
             {{R"("medium":"bath/water")", R"("medium":"mud")"}, {"water", "bath/pool-water"}, {"medium", "mud"}},
         })
        check(yard, models, "pieces/s_0_-1.things.jsonl", lost);
    check(cave, models_of("cave"), "pieces/s_0_0.ground.jsonl",
          {{R"("lowerChain":{"id":"back-wall-lower")", R"("lowerChain":{"id":"back-wall-loser")"},
           {"patch", "cave-floor"},
           {"record", "back-wall-loser"}});
    // A refusal inside holds only the first part of a long name.
    const auto things = yard.read("pieces/s_0_-1.things.jsonl");
    const auto longer = std::string(R"("numericId":"116","assetId":")").append(200, 'i').append("\"");
    yard.write({"pieces/s_0_-1.things.jsonl", changed(things, {R"("numericId":"116","assetId":"item")", longer})});
    const auto answer = pages_of(yard.path(""), models);
    CHECK(refused(answer).fault == folder_fault::missing_target);
    REQUIRE(refused(answer).names);
    CHECK(refused(answer).names->thing == crate);
    CHECK_FALSE(refused(answer).names->target);
    // Without any models there is not one page.
    CHECK(refused(pages_of(cave.path(""), nullptr)).fault == folder_fault::missing_target);
}

TEST_CASE("old object numbers keep all forty bits of their page number") {
    struct example {
        std::int64_t before;
        std::int64_t after;
        std::string_view path;
    };
    constexpr std::array<example, 7> examples{{
        {101, 1, "pages/numbers_0.jsonl"},
        {102, 4095, "pages/numbers_0.jsonl"},
        {103, 4096, "pages/numbers_1.jsonl"},
        {104, 8'796'093'022'207, "pages/numbers_2147483647.jsonl"},
        {105, 8'796'093'022'208, "pages/numbers_2147483648.jsonl"},
        {110, 17'592'186'044'416, "pages/numbers_4294967296.jsonl"},
        {111, 4'503'599'627'370'495, "pages/numbers_1099511627775.jsonl"},
    }};
    const map_copy copy("yard");
    copy.edit("map.json", {R"("numericIdHighWaterMark": "117")", R"("numericIdHighWaterMark": "4503599627370495")"});
    constexpr std::string_view piece = "pieces/s_0_-1.things.jsonl";
    auto things = copy.read(piece);
    const auto field = [](std::int64_t value) { return "\"numericId\":\"" + std::to_string(value) + "\""; };
    for (const auto& row : examples)
        things = changed(std::move(things), {field(row.before), field(row.after)});
    copy.write({piece, things});
    const auto written = pages_of(copy.path(""), models_of("yard"));
    REQUIRE(std::holds_alternative<written_files>(written));
    for (const auto& file : std::get<written_files>(written)) {
        const auto path = folder_path(file.name);
        if (!path)
            FAIL("The writer gave a page without a file name");
        else
            copy.write({*path, file.text});
    }
    const opened folder(copy);
    for (const auto& row : examples) {
        CAPTURE(row.after);
        folder_budget budget;
        const auto page = folder.map().numbers_with(row.after, budget);
        const auto& found = given(page);
        CHECK(found.find(row.after) != nullptr);
        CHECK(found.file.text() == copy.read(row.path));
    }
}

TEST_CASE("a name with slashes at any place is found where the writer has put it") {
    constexpr std::array<std::string_view, 7> names{"/", "///", "/x", "/x/", "a/", "a//b", "b//"};
    const auto row = [](std::string_view name) {
        return std::string(R"({"placement":{"id":")")
            .append(name)
            .append(R"(","kind":"item","x":-2,"z":-2,"y":0,"yaw":0,"scale":1,"tags":[],"assetId":"item"}})"
                    "\n\n");
    };
    std::string rows;
    for (const auto name : names)
        rows.append(row(name));
    // Enough others that the names no longer stand on one page.
    for (int n = 1000; n < 7000; ++n)
        rows.append(row("n" + std::to_string(n)));
    const map_copy copy("yard");
    constexpr std::string_view piece = "pieces/s_-1_-1.things.jsonl", post = R"({"placement":{"id":"post")";
    copy.write({piece, changed(copy.read(piece), {post, rows.append(post)})});
    const auto written = pages_of(copy.path(""), models_of("yard"));
    REQUIRE(std::holds_alternative<written_files>(written));
    for (const auto& file : std::get<written_files>(written))
        copy.write({folder_path(file.name).value_or(""), file.text});
    const opened folder(copy);
    REQUIRE(folder.map().start().id_buckets > 2);
    for (const auto name : names) {
        CAPTURE(name);
        folder_budget budget;
        const auto found = folder.map().find_name(name, budget);
        REQUIRE(std::holds_alternative<std::vector<name_home>>(found));
        CHECK(std::get<std::vector<name_home>>(found) ==
              std::vector<name_home>{{{-1, -1}, thing_kind::placement, false}});
    }
}

TEST_CASE("of two rows with the same name or number the later one is refused") {
    struct twin {
        text_change change;
        /// A part of the row that stands later, in the order of the squares.
        std::string_view later;
    };
    const map_copy copy("yard");
    const auto models = models_of("yard");
    constexpr std::string_view first = "pieces/s_-1_-1.things.jsonl", second = "pieces/s_0_-1.things.jsonl";
    const auto line_of = [](std::string_view text, std::string_view part) {
        const auto at = text.find(part);
        REQUIRE(at != std::string_view::npos);
        return 1 + std::ranges::count(text.substr(0, at), '\n');
    };
    for (const auto& [change, later] :
         {twin{{R"("id":"post")", R"("id":"crate")"}, R"({"placement":{"id":"crate")"},
          twin{{R"("name":"pond")", R"("name":"green")"}, R"("name":"green")"},
          twin{{R"("numericId":"117")", R"("numericId":"101")"}, R"("numericId":"101")"}}) {
        CAPTURE(change.to);
        const auto before = copy.read(first);
        copy.write({first, changed(before, change)});
        const auto answer = pages_of(copy.path(""), models);
        copy.write({first, before});
        const auto& failure = refused(answer);
        CHECK(failure.fault == folder_fault::number_refused);
        CHECK(folder_path(failure.file) == second);
        CHECK(failure.line == line_of(copy.read(second), later));
    }
}

TEST_CASE("a name and a number stand once in a whole map") {
    const map_copy copy("yard");
    const auto models = models_of("yard");
    const auto check = [&](const text_change& change, std::optional<std::int64_t> number,
                           std::string_view file = "pieces/s_-1_-1.things.jsonl") {
        CAPTURE(change.to);
        const auto before = copy.read(file);
        copy.write({file, changed(before, change)});
        const auto answer = pages_of(copy.path(""), models);
        copy.write({file, before});
        const auto& failure = refused(answer);
        CHECK(failure.fault == folder_fault::number_refused);
        CHECK(failure.number == number);
        CHECK(failure.line.has_value());
    };
    // Two buildings bind it, although one of them is removed.
    check({R"("worldId":"canopy/roof")", R"("worldId":"b/roof")"}, std::nullopt, "pieces/s_0_-1.things.jsonl");
    // A floor of map.json.
    check({R"("surface":{"id":"ledge")", R"("surface":{"id":"exterior")"}, std::nullopt);
    check({R"("numericId":"117")", R"("numericId":"116")"}, 116);
    // A removed building keeps this one for another name.
    check({R"("numericId":"117")", R"("numericId":"114")"}, 114);
    // One above the old mark, one above the mark of a square, and one of a square that is not there.
    check({R"("numericId":"117")", R"("numericId":"119")"}, 119);
    for (const square_place giver : {square_place{0, -1}, square_place{-32768, -32768}}) {
        const auto number = number_of({giver, 1}).value_or(0);
        check({R"("numericId":"117")", "\"numericId\":\"" + std::to_string(number) + "\""}, number);
    }
}

TEST_CASE("an object, a spawn and an area have a name that a person can see") {
    const map_copy copy("yard");
    const auto models = models_of("yard");
    struct named_row {
        std::string_view file;
        std::string_view start;
        std::string_view name;
    };
    constexpr std::string_view west = "pieces/s_-1_-1.things.jsonl", east = "pieces/s_0_-1.things.jsonl";
    for (const auto& [file, start, name] : {named_row{west, R"({"placement":{"id":)", R"("post")"},
                                            {west, R"({"area":{"order":1,"name":)", R"("pond")"},
                                            {east, R"({"spawn":{"id":)", R"("rat")"},
                                            {east, R"({"playerSpawn":{"id":)", R"("gate")"}}) {
        CAPTURE(start);
        const auto before = copy.read(file);
        const auto old = std::string(start).append(name);
        const auto line = std::ranges::count(before.substr(0, before.find(old)), '\n') + 1;
        for (const std::string_view blank : {R"("")", R"(" ")", R"("\t\u00A0\u2003\u3000")"}) {
            CAPTURE(blank);
            copy.write({file, changed(before, {old, std::string(start).append(blank)})});
            const auto answer = pages_of(copy.path(""), models);
            const auto& failure = refused(answer);
            CHECK(failure.fault == folder_fault::malformed);
            CHECK(folder_path(failure.file) == file);
            CHECK(failure.line == static_cast<std::uint64_t>(line));
        }
        // A space without a width is a letter for format 9.
        copy.write({file, changed(before, {old, std::string(start).append(R"("\u200B")")})});
        CHECK(std::holds_alternative<written_files>(pages_of(copy.path(""), models)));
        copy.write({file, before});
    }
}

TEST_CASE("a transform moves only a row beside it, and an attachment needs its object there") {
    const map_copy copy("yard");
    const auto models = models_of("yard");
    constexpr std::string_view file = "pieces/s_0_-1.things.jsonl", beyond = "pieces/s_-1_-1.things.jsonl";
    const auto before = copy.read(file), before_beyond = copy.read(beyond);
    const auto line_of = [](std::string_view text, std::size_t at) {
        return static_cast<std::uint64_t>(std::ranges::count(text.substr(0, at), '\n') + 1);
    };
    // Puts one more transform in its place among the others, or before the floors.
    const auto with_transform = [&](std::string text, std::string_view kind, std::string_view owner) {
        constexpr std::string_view start = R"({"transform":{"kind":")";
        const auto made = std::string(start).append(kind).append(R"(","ownerId":")").append(owner).append("\"");
        auto at = std::min(text.find(start), text.find(R"({"surface")"));
        while (text.compare(at, start.size(), start) == 0 &&
               text.substr(at, text.find(",\"transform\"", at) - at) < made)
            at = text.find("\n\n", at) + 2;
        text.insert(at, made + R"(,"transform":{"x":66,"y":1,"z":-7,"yawRadians":0.25,"scale":1},"sourceDigest":")" +
                            std::string(64, 'a') + "\"}}\n\n");
        return std::pair(text, at);
    };
    enum class outcome : std::uint8_t { moves, rests, refused };
    struct owned_row {
        std::string_view kind;
        std::string_view owner;
        outcome here;
        outcome beyond;
    };
    const auto still = pages_without_digests(pages_of(copy.path(""), models));
    const auto check = [&](const owned_row& row, std::string_view things, const std::string& plain, outcome expected) {
        CAPTURE(row.kind);
        CAPTURE(row.owner);
        CAPTURE(things);
        const auto [text, at] = with_transform(plain, row.kind, row.owner);
        copy.write({things, text});
        const auto answer = pages_of(copy.path(""), models);
        copy.write({things, plain});
        if (expected != outcome::refused) {
            CHECK((pages_without_digests(answer) == still) == (expected == outcome::rests));
            return;
        }
        const auto& failure = refused(answer);
        CHECK(failure.fault == folder_fault::missing_target);
        CHECK(folder_path(failure.file) == things);
        CHECK(failure.line == line_of(text, at));
        REQUIRE(failure.names);
        CHECK(failure.names->thing == named_thing{"transform", std::string(row.owner)});
        const auto kind = row.kind == "Placement" ? "placement" : row.kind == "Light" ? "light" : "surface";
        CHECK(failure.names->target == named_thing{kind, std::string(row.owner)});
    };
    // Format 9 lets each of these through, wherever they stand. It moves only the first four in a scene, and the floor
    // of map.json would stand in things.
    for (const auto& row : {owned_row{"Placement", "crate", outcome::moves, outcome::refused},
                            {"Light", "beacon", outcome::moves, outcome::refused},
                            {"Placement", "post", outcome::refused, outcome::moves},
                            {"Surface", "exterior", outcome::refused, outcome::refused},
                            // Children of a packed building, one by its own name and one that a model brings.
                            {"Placement", "a/roof", outcome::rests, outcome::rests},
                            {"Surface", "prefab/a/Surface/deck%2Fdeck-support%2Ffloor", outcome::rests, outcome::rests},
                            // The child of a removed building, a building and a thing of another kind.
                            {"Placement", "canopy/roof", outcome::rests, outcome::rests},
                            {"Placement", "tower", outcome::rests, outcome::rests},
                            {"Marker", "crate", outcome::rests, outcome::rests},
                            // What nobody has.
                            {"Placement", "ghost", outcome::rests, outcome::rests},
                            {"WaterMedium", "ghost", outcome::rests, outcome::rests}}) {
        check(row, file, before, row.here);
        check(row, beyond, before_beyond, row.beyond);
    }

    constexpr std::string_view attachment = R"({"attachment":{"placementId":"b/deck","resourceId":"deck-support")";
    const auto row = before.find(attachment);
    for (const std::string_view owner : {"canopy/roof", "ghost", "post", "tower", "tower/deck"}) {
        CAPTURE(owner);
        const auto other = std::string(R"({"attachment":{"placementId":")").append(owner);
        copy.write({file, changed(before, {attachment, other + R"(","resourceId":"deck-support")"})});
        const auto answer = pages_of(copy.path(""), models);
        const auto& failure = refused(answer);
        CHECK(failure.fault == folder_fault::missing_target);
        CHECK(failure.line == line_of(before, row));
        REQUIRE(failure.names);
        CHECK(failure.names->thing == named_thing{"attachment", "deck-support"});
        CHECK(failure.names->target == named_thing{"placement", std::string(owner)});
    }
    // Once retired it names nothing, so its object and its children can be gone.
    auto retired = before.substr(row, before.find('\n', row) - row);
    const auto size = retired.size();
    retired = changed(std::move(retired), {R"("placementId":"b/deck")", R"("placementId":"ghost")"});
    retired = changed(std::move(retired), {R"("worldId":"prefab/b/)", R"("worldId":"prefab/ghost/)"});
    retired.insert(retired.size() - 2, R"(,"retired":true)");
    copy.write({file, std::string(before).replace(row, size, retired)});
    const auto answer = pages_of(copy.path(""), models);
    if (const auto* failure = std::get_if<folder_failure>(&answer))
        FAIL_CHECK(describe(*failure));
}

TEST_CASE("a roof that is gone may stay in the list of the roofs, and leads nowhere") {
    const map_copy copy("yard");
    constexpr std::string_view file = "pieces/s_-1_-1.things.jsonl", post = R"({"placement":{"id":"post")";
    const auto before = copy.read(file);
    const auto row = before.find(post);
    const auto end = before.find("\n\n", row) + 2;
    // The object of the removed building stood in the other square.
    copy.write(
        {file, std::string(before).insert(end, R"({"roof":{"scope":"World","kind":"Placement","id":"canopy/roof"}})"
                                               "\n\n")});
    const auto answer = pages_of(copy.path(""), models_of("yard"));
    if (const auto* failure = std::get_if<folder_failure>(&answer))
        FAIL(describe(*failure));
    CHECK(rows_with(answer, folder_kind::reach, "canopy/roof").empty());
}

TEST_CASE("a removed building names nothing") {
    const map_copy copy("yard");
    constexpr std::string_view file = "pieces/s_0_-1.things.jsonl";
    const auto before = copy.read(file);
    const auto row = before.find(R"({"instance":{"id":"b")");
    const auto room = before.find(R"("surfaceId":"exterior")", row);
    REQUIRE(room < before.find('\n', row));
    auto after = before;
    copy.write({file, after.replace(room, 22, R"("surfaceId":"interior")")});
    CHECK(std::holds_alternative<written_files>(pages_of(copy.path(""), models_of("yard"))));
}

TEST_CASE("the squares and the box of an area") {
    const lattice_frame metres{{1, 1}, {1, 100}, row_direction::positive_z};
    const auto area = [&](std::vector<lattice_address> points, std::optional<effective_transform> pose = std::nullopt) {
        const lattice_points part{metres, std::move(points), pose};
        const auto found = area_of(std::span(&part, 1));
        CHECK(found.squares() == static_cast<std::uint64_t>(found.last.x - found.first.x + 1) *
                                     static_cast<std::uint64_t>(found.last.z - found.first.z + 1));
        return found;
    };
    const auto check = [](const reach_area& found, square_place first, square_place last,
                          const std::array<std::int64_t, 4>& box) {
        CHECK(found.first == first);
        CHECK(found.last == last);
        CHECK(found.box == box);
    };
    const std::vector<lattice_address> square{{0, 0, 1}, {64, 64, 1}};
    check(area(square), {0, 0}, {0, 0}, {0, 0, 6400, 6400});
    CHECK_FALSE(area(square).leaves({0, 0}));
    CHECK(area(square).leaves({0, 1}));
    // Centimetres are rounded outward on both sides of zero.
    check(area({{-1, 1, 3}, {1, 2, 3}}), {-1, 0}, {0, 0}, {-34, 33, 34, 67});
    // A pose widens the box, also one that moves nothing, and then both ends count.
    check(area(square, effective_transform{0, 0, 0, 0, 1}), {-1, -1}, {1, 1}, {-1, -1, 6401, 6401});
}

TEST_CASE("the outermost points of a line make the same box as all of them") {
    const lattice_frame frame{{3, 7}, {1, 100}, row_direction::negative_z};
    const std::vector<std::optional<effective_transform>> poses{std::nullopt, effective_transform{0, 0, 0, 0, 1},
                                                                effective_transform{10.1, 0, -40.3, 0.3, 1.2},
                                                                effective_transform{-7, 2, 5, -2.2, 0.75}};
    for (std::size_t at = 0; at < poses.size(); ++at) {
        CAPTURE(at);
        lattice_points all{frame, {}, poses[at]};
        for (std::int64_t n = 0; n < 2'000; ++n)
            all.points.push_back(
                {(n * 7'919) % 1'013 - 500, (n * 104'729) % 977 - 300, static_cast<std::int32_t>(1 + n % 5)});
        const lattice_points few{frame, outermost(all.frame, all.points, all.pose), poses[at]};
        CHECK(few.points.size() <= 8);
        const auto same = [](const scene_box& a, const scene_box& b) {
            return a.min_x == b.min_x && a.min_z == b.min_z && a.max_x == b.max_x && a.max_z == b.max_z;
        };
        CHECK(same(widened_box(few), widened_box(all)));
        const auto area = area_of(std::span(&few, 1)), whole = area_of(std::span(&all, 1));
        CHECK(area.first == whole.first);
        CHECK(area.last == whole.last);
        CHECK(area.box == whole.box);
    }
}

TEST_CASE("floor patches beyond either world edge never reach back across it") {
    const map_copy copy("shore");
    const auto models = models_of("shore");
    constexpr std::string_view file = "pieces/s_0_0.ground.jsonl";
    constexpr std::string_view upper = R"("surfaceId":"upper","slotX":"0")";
    const auto before = copy.read(file);
    for (const std::int64_t slot : {-4'294'967'296LL, -32769LL, -32768LL, 32767LL, 32768LL, 4'294'967'296LL}) {
        CAPTURE(slot);
        const auto x = std::to_string(slot);
        copy.write({file, changed(before, {upper, R"("surfaceId":"upper","slotX":")" + x + "\""})});
        const loose_pieces pieces(copy.path(""));
        folder_budget budget(4ULL * 1024 * 1024);
        const auto answer = write_pages(pieces.pieces(), models, budget);
        if (const auto* failed = std::get_if<folder_failure>(&answer)) {
            FAIL_CHECK(describe(*failed));
            continue;
        }
        const auto reaches = rows_with(answer, folder_kind::reach, R"("patch","upper")");
        if (slot == -32768 || slot == 32767) {
            REQUIRE(reaches.size() == 1);
            CHECK(reaches.front().starts_with("[\"in\"," + x + ",0,"));
        } else {
            CHECK(reaches.empty());
        }
    }
}

TEST_CASE("a transform keeps its binary64 value, and an object carries its light along") {
    const map_copy copy("yard");
    const auto models = models_of("yard");
    constexpr std::string_view file = "pieces/s_0_-1.things.jsonl";
    const auto before = copy.read(file);
    const auto rows_after = [&](const std::string& after, folder_kind kind, std::string_view part) {
        copy.write({file, after});
        const auto answer = pages_of(copy.path(""), models);
        const auto found = rows_with(answer, kind, part);
        REQUIRE(found.size() == 1);
        return std::string(found.front());
    };
    CHECK(rows_after(changed(before, {R"("ownerId":"b/entry","transform":{"x":12.25)",
                                      R"("ownerId":"b/entry","transform":{"x":14.486716729702172)"}),
                     folder_kind::places, "\"b/entry\"") ==
          R"(["marker","b/entry","Entry b","entrance",null,true,14.486716729702172,1.7000000476837158,-3.125,0,-1])");
    // Without a transform of its own the lamp hangs where the transform of its doorway is.
    const auto lamp = before.find(R"({"transform":{"kind":"Light","ownerId":"b/lamp")");
    REQUIRE(lamp != std::string::npos);
    auto hanging = before;
    hanging.erase(lamp, before.find("\n\n", lamp) + 2 - lamp);
    CHECK(rows_after(changed(hanging, {R"("ownerId":"b/doorway","transform":{"x":14.486716729702172)",
                                       R"("ownerId":"b/doorway","transform":{"x":62.5)"}),
                     folder_kind::reach, "\"b/lamp\"") ==
          R"(["in",1,-1,"light","b/lamp",null,0,-1,5993,-967,6954,-6,"06745a26775ede3477a1dafdecd8fdc3"])");
    // A light that a building hangs on an object outside stretches the box of the building to there.
    constexpr std::string_view first = R"("name":"Entry tower")", list = R"("overrides":[)";
    auto outside = before;
    outside.insert(outside.rfind(list, outside.find(first)) + list.size(),
                   R"({"type":"Replace","child":{"kind":"Light","key":"lamp"},"value":{"type":"Light",)"
                   R"("key":{"kind":"Light","key":"lamp"},"value":{"payloadVersion":1,"id":"lamp",)"
                   R"("owner":{"scope":"World","kind":"Placement","id":"post"},"position":{"x":2,"y":2,"z":0},)"
                   R"("colour":{"x":1,"y":1,"z":1},"intensity":1,"radius":4,"castShadows":false},)"
                   R"("localTransform":{"position":{"x":0,"y":0,"z":0},"yawRadians":0,"scale":1},"references":[]}},)");
    CHECK(rows_after(outside, folder_kind::reach, R"(["in",0,0,"instance","tower")") ==
          R"(["in",0,0,"instance","tower",null,0,-1,-401,-934,2971,201,"9ef7183bd5c834850db3d0614add6f7c"])");
}

TEST_CASE("a building has the same marker packed and unpacked, where binary32 rounds its place") {
    const map_copy copy("yard");
    constexpr std::string_view room_outside = "pieces/s_0_-4.ground.jsonl";
    const auto ground = copy.read(room_outside);
    std::filesystem::remove_all(copy.path("pieces"));
    std::filesystem::create_directory(copy.path("pieces"));
    copy.write({room_outside, ground});
    const auto models = models_of("yard");
    // The plants of the yard grow on a floor that is not here.
    const auto text = read_bytes("fixtures/map/unpacked-marker.tsv"),
               settings = changed_everywhere(copy.read("map.json"), {R"("ledge")", R"("exterior")"});
    const auto page_row = [&](std::string_view state, folder_kind kind, std::string_view part,
                              const text_change& change = {}) {
        square_rows rows;
        for (const auto line : split(text, '\n'))
            if (const auto cells = split(line, '\t'); cells.size() == 3 && cells[0] == state)
                for (std::size_t list = 0; list < thing_list_names.size(); ++list)
                    if (thing_list_names[list] == cells[1])
                        rows.things[list].push_back(cells[2]);
        // Packed, the building brings this medium itself.
        copy.write({"map.json", state == "packed"
                                    ? changed(settings, {R"("key": "bath/water")", R"("key": "pond/water")"})
                                    : settings});
        folder_budget budget;
        copy.write({"pieces/s_0_-1.things.jsonl", changed(write_things({0, -1}, "\"yard\"", 0, rows, budget), change)});
        const auto answer = pages_of(copy.path(""), models);
        if (const auto* failure = std::get_if<folder_failure>(&answer))
            FAIL(describe(*failure));
        const auto found = rows_with(answer, kind, part);
        REQUIRE(found.size() == 1);
        return std::string(found.front());
    };
    constexpr std::string_view marker = R"(["marker","bath/entry")";
    const auto packed = page_row("packed", folder_kind::places, marker);
    // Beside a medium of the same name in map.json the building is refused.
    copy.write({"map.json", settings});
    const auto twice = pages_of(copy.path(""), models);
    CHECK(refused(twice).fault == folder_fault::number_refused);
    CHECK(page_row("unpacked", folder_kind::places, marker) == packed);
    // Computed from the binary32 numbers of the building. Their decimal texts would give 4.491554280037548.
    CHECK(packed == R"(["marker","bath/entry","Bath entry","entrance",null,true,4.491554188015396,1,)"
                    "-22.13695458911856,0,-1]");
    // The box is the one of its children. The building itself stands to the south of all of them.
    CHECK(
        page_row("packed", folder_kind::reach, "\"instance\"", {R"("position":{"x":2.1)", R"("position":{"x":60.1)"}) ==
        R"(["in",1,-1,"instance","bath",null,0,-1,5969,-2494,6530,-1933,"9114be20f000ff701977830b4bc8dee5"])");
}

TEST_SUITE_END();
