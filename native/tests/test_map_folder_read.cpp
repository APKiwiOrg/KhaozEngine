#include "map_folder_checks.hpp"
#include "map_loose_pieces.hpp"

#include "worlddata/json/js_escape.hpp"
#include "worlddata/map/folder_digests.hpp"
#include "worlddata/map/folder_name_pages.hpp"
#include "worlddata/map/folder_numbers.hpp"
#include "worlddata/map/map_folder.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <map>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

std::string digest_text(const short_digest& digest) {
    std::string text;
    for (const auto unit : digest)
        for (const auto part : {std::to_integer<unsigned>(unit) >> 4U, std::to_integer<unsigned>(unit) & 15U})
            text.push_back("0123456789abcdef"[part]);
    return text;
}

/// Reads every page of a region, and gives the digest that its rows make.
std::optional<std::string> read_region(const khaoz::fp::FpScope& scope, const map_folder& map,
                                       const region_entry& entry, folder_budget& budget) {
    const auto page = map.region(entry.place, budget);
    const auto& region = given(page);
    std::vector<std::string> texts;
    std::vector<placed_digest> squares;
    texts.reserve(region.squares.size());
    for (const auto& square : region.squares) {
        CHECK(region.square(square.place) == &square);
        square_digests kinds;
        bool any = false;
        for (std::size_t kind = 0; kind < kinds.size(); ++kind)
            if (const auto& digest = square.digests[kind]) {
                kinds[kind] = digest_text(*digest);
                any = true;
            }
        if (any)
            squares.push_back({square.place, texts.emplace_back(square_digest(scope, square.place, kinds))});
    }
    if (entry.reach) {
        const auto reach = map.reach(entry.place, budget);
        std::size_t rows = 0;
        for (const auto& square : region.squares) {
            const auto things = given(reach).things_of(square.place);
            rows += things.size() + given(reach).names_of(square.place).size();
            for (const auto& thing : things)
                CHECK(thing.square == square.place);
        }
        CHECK(rows == given(reach).things.size() + given(reach).names.size());
        CHECK(rows != 0);
        budget.release(given(reach).retained_bytes());
    }
    budget.release(region.retained_bytes());
    return squares.empty() ? std::nullopt : std::optional(region_digest(scope, entry.place, squares));
}

} // namespace

TEST_SUITE_BEGIN("map_folder_read");

TEST_CASE("the name of a file is made from its numbers alone") {
    using enum folder_kind;
    struct name_row {
        folder_file file;
        std::string_view name;
    };
    for (const auto& row :
         std::array<name_row, 18>{{{{settings}, "map.json"},
                                   {{world}, "world.jsonl"},
                                   {{models}, "pages/models.jsonl"},
                                   {{things, {-1, 0}}, "pieces/s_-1_0.things.jsonl"},
                                   {{ground, {32767, -32768}}, "pieces/s_32767_-32768.ground.jsonl"},
                                   {{ground, {32768, 0}}, ""},
                                   {{things, {0, -32769}}, ""},
                                   {{plants, {-4096, 4095}, 65535}, "pieces/r_-4096_4095.p65535.plants.jsonl"},
                                   {{plants, {0, 0}, 0}, ""},
                                   {{plants, {0, 0}, 65536}, ""},
                                   {{region, {4096, 0}}, ""},
                                   {{reach, {2, -3}}, "pages/r_2_-3.reach.jsonl"},
                                   {{places, {0, 0}}, "pages/r_0_0.places.jsonl"},
                                   {{region_numbers, {0, -4097}}, ""},
                                   {{ids, {}, 7}, "pages/ids_7.jsonl"},
                                   {{ids, {}, 2'147'483'648}, ""},
                                   {{numbers, {}, 1'099'511'627'776}, ""},
                                   {{numbers, {}, -1}, ""}}})
        CHECK(folder_path(row.file).value_or("") == row.name);

    // A region is eight squares, and rounding is always down.
    for (const auto& [square, region_at] :
         {std::pair{-32768, -4096}, {-9, -2}, {-8, -1}, {-1, -1}, {0, 0}, {7, 0}, {8, 1}, {32767, 4095}})
        CHECK(region_of({square, -1}) == square_place{region_at, -1});
}

TEST_CASE("a map opens with its revision and its digests") {
    const khaoz::fp::FpScope scope;
    const auto table = read_bytes("fixtures/map/format-10/worlds.tsv");
    for (const auto line : split(table, '\n')) {
        const auto columns = split(line, '\t');
        CAPTURE(columns[0]);
        const auto place = "fixtures/map/format-10/" + std::string(columns[0]);
        opened folder(place);
        const auto& map = folder.map();
        CHECK(map.start().map_id == "\"" + std::string(columns[0]) + "\"");
        CHECK(hex_text(map.start().revision.sha256) == columns[1]);
        CHECK(map.settings().digest() == columns[2]);
        CHECK(map.settings().walk_digest() == columns[3]);
        CHECK(map.world_digest() == columns[4]);
        CHECK(map.staged_files() == 0);
        CHECK(folder.budget.used() == map.retained_bytes());

        for (const auto surface : map.settings().surfaces()) {
            const auto* digest = map.settings().surface_digest(value_of(surface, "id"));
            REQUIRE(digest != nullptr);
            CHECK(*digest == surface_settings_digest(scope, surface));
        }
        CHECK(map.settings().surface_digest("\"no such floor\"") == nullptr);

        for (const auto& region : map.start().regions) {
            CHECK(map.start().region(region.place) == &region);
            const auto digest = read_region(scope, map, region, folder.budget);
            CHECK(digest == (region.digest ? std::optional(hex_text(*region.digest)) : std::nullopt));
        }
        std::size_t names = 0;
        for (const auto& file : map.start().ids) {
            const auto ids = map.ids(file.n, folder.budget);
            for (const auto& row : given(ids).ids)
                names += !row.kept;
        }
        CHECK(names != 0);
        const auto models = map.models(folder.budget);
        REQUIRE(std::holds_alternative<std::optional<models_page>>(models));
        CHECK(std::get<std::optional<models_page>>(models).has_value() == map.start().models.has_value());
    }
}

TEST_CASE("an open map says whether its models were compared, and which one has changed") {
    for (const auto& name : public_maps()) {
        CAPTURE(name);
        opened folder(std::string("fixtures/map/format-10/").append(name));
        CHECK(folder.map().models_unchecked());
        folder_budget budget;
        CHECK_FALSE(folder.map().check_models(*models_of(name), budget).has_value());
        CHECK_FALSE(folder.map().models_unchecked());
        CHECK(budget.used() == 0);
        if (budget.peak() == 0)
            continue;
        // A comparison that found no room has compared nothing.
        folder_budget little(budget.peak() - 1);
        const auto refusal = folder.map().check_models(*models_of(name), little);
        CHECK(refusal.value_or(folder_failure{}).fault == folder_fault::over_budget);
        CHECK(folder.map().models_unchecked());
        CHECK_FALSE(folder.map().check_models(*models_of(name), budget).has_value());
        CHECK_FALSE(folder.map().models_unchecked());
    }
    const auto deck = read_bytes("fixtures/map/maps/yard/assets/deck-support"),
               tower = read_bytes("fixtures/map/maps/yard/assets/tower");
    opened folder(std::string_view("fixtures/map/format-10/yard"));
    struct changed_model {
        std::shared_ptr<const verified_assets> models;
        folder_fault fault;
        named_thing model;
        std::uint64_t line;
    };
    // The last map has none of these models, so the first row counts.
    for (const auto& [models, fault, model, line] :
         {changed_model{
              yard_models_with({{"assets/deck-support", changed(deck, {R"("numerator":1,"denominator":100)",
                                                                       R"("numerator":1,"denominator":50)"})}}),
              folder_fault::models_changed,
              {"asset", "deck"},
              2},
          {yard_models_with({{"assets/tower", changed(tower, {R"("intensity":1)", R"("intensity":2)"})}}),
           folder_fault::models_changed,
           {"prefab", "tower"},
           7},
          {models_of("shore"), folder_fault::missing_target, {"asset", "deck"}, 2}}) {
        CAPTURE(model.name);
        folder_budget budget;
        const auto failure = folder.map().check_models(*models, budget);
        REQUIRE(failure.has_value());
        const auto& found = failure.value_or(folder_failure{});
        CHECK(found.fault == fault);
        CHECK(folder_path(found.file) == "pages/models.jsonl");
        CHECK(found.line == line);
        REQUIRE(found.names);
        CHECK(found.names->thing == model);
        CHECK(folder.map().models_unchecked());
        // Nothing else about the map has changed.
        CHECK(given(folder.map().region({0, -1}, budget)).squares.size() == 2);
        CHECK_FALSE(folder.map().check_models(*models_of("yard"), budget).has_value());
        CHECK_FALSE(folder.map().models_unchecked());
    }
}

TEST_CASE("names, numbers and places lead to their squares") {
    const opened folder("fixtures/map/format-10/yard");
    const auto& map = folder.map();
    folder_budget budget;
    const auto homes = [&](std::string_view name) {
        const auto found = map.find_name(name, budget);
        REQUIRE(std::holds_alternative<std::vector<name_home>>(found));
        return std::get<std::vector<name_home>>(found);
    };
    CHECK(homes("a/deck") == std::vector<name_home>{{{0, -1}, thing_kind::placement, false}});
    CHECK(homes("canopy/roof") == std::vector<name_home>{{{0, -1}, thing_kind::placement, true}});
    CHECK(homes("post") == std::vector<name_home>{{{-1, -1}, thing_kind::placement, false}});
    CHECK(homes("a/deck/").empty());
    CHECK(homes("").empty());
    CHECK(budget.used() == 0);

    const auto numbers = map.numbers_with(114, budget);
    const auto* number = given(numbers).find(114);
    REQUIRE(number != nullptr);
    CHECK(number->id == "\"canopy/item\"");
    CHECK(number->kept);
    CHECK(given(numbers).find(100) == nullptr);
    // Above the old mark there is no page, and that is no fault.
    CHECK_FALSE(std::get<std::optional<numbers_page>>(map.numbers_with(118, budget)).has_value());

    const auto places = map.places({0, -1}, budget);
    const auto& rows = given(places).places;
    REQUIRE(rows.size() == 9);
    CHECK(rows.front().kind == place_kind::area);
    CHECK_FALSE(rows.front().at.has_value());
    CHECK(rows[4].id == "\"hearth\"");
    CHECK(rows[4].at.value_or(place_entry::point{}).x == 3.25);
    CHECK(rows[4].at.value_or(place_entry::point{}).y == 0.0);
    CHECK(rows.back().archetype == "\"rat\"");
    CHECK_FALSE(rows.back().at.value_or(place_entry::point{0, 1, 0}).y.has_value());

    // A spawn has the numbers of format 9, which are binary32, and a marker has binary64.
    const map_copy copy("yard");
    constexpr std::string_view page = "pages/r_0_-1.places.jsonl";
    copy.edit(page, {"true,5.5,null,-12", "true,0.1,null,0.3"});
    copy.edit(page, {"true,3.25,0,-4", "true,0.1,0,0.3"});
    const opened changed_folder(copy);
    const auto changed_places = changed_folder.map().places({0, -1}, budget);
    const auto place_of_row = [&](std::size_t at) {
        return given(changed_places).places[at].at.value_or(place_entry::point{});
    };
    CHECK(place_of_row(8).x == double{0.1F});
    CHECK(place_of_row(8).z == double{0.3F});
    CHECK(place_of_row(4).x == 0.1);
    CHECK(place_of_row(4).z == 0.3);
}

TEST_CASE("a number says which square has given it") {
    struct given_row {
        square_number given;
        std::int64_t number;
    };
    for (const auto& row : {given_row{{{-32768, -32768}, 1}, 4503599627370497},
                            {{{-1, 0}, 1}, 6755365081317377},
                            {{{0, 0}, 5}, 6755433800794117},
                            {{{32767, 32767}, 1048575}, 9007199254740991}}) {
        CHECK(number_of(row.given) == row.number);
        CHECK(given_by(row.number) == row.given);
    }
    CHECK_FALSE(number_of({{0, 0}, 0}).has_value());
    CHECK_FALSE(number_of({{0, 0}, 1048576}).has_value());
    CHECK_FALSE(number_of({{32768, 0}, 1}).has_value());
    for (const std::int64_t number : {std::int64_t{4503599627370495}, std::int64_t{4503599627370496},
                                      std::int64_t{9007199254740992}, std::int64_t{-1}})
        CHECK_FALSE(given_by(number).has_value());

    // A number of a square stands on the page of the region that made it, wherever its owner is now.
    const map_copy copy("yard");
    const auto page = [&](std::int64_t number) {
        return R"({"formatVersion":10,"map":"yard","page":"numbers","x":0,"z":-1})"
               "\n[\"" +
               std::to_string(number) + "\",\"placement\",\"post\",-1,-1]\n{\"end\":true}\n";
    };
    const auto own = number_of({{7, -8}, 5}).value_or(0);
    const auto text = page(own);
    constexpr std::string_view name = "pages/r_0_-1.numbers.jsonl";
    copy.write({name, text});
    const auto places = reference(copy.read("pages/r_0_-1.places.jsonl"));
    copy.edit("world.jsonl", {places, places + ",\"numbers\":" + reference(text)});
    folder_budget budget;
    const opened folder(copy);
    const auto found = folder.map().numbers_with(own, budget);
    const auto* entry = given(found).find(own);
    REQUIRE(entry != nullptr);
    CHECK(entry->square == square_place{-1, -1});
    copy.save(name, page(number_of({{7, 0}, 5}).value_or(0)));
    CHECK(refused(opened(copy).map().numbers_with(own, budget)).fault == folder_fault::other_owner);

    copy.edit("pages/numbers_0.jsonl", {"[\"117\"", "[\"118\""});
    const auto above = refused(opened(copy).map().numbers_with(1, budget));
    CHECK(above.fault == folder_fault::number_refused);
    CHECK(above.number == 118);
}

TEST_CASE("a name is found whichever of its pages holds it") {
    CHECK(id_buckets_of("a", 8) == std::vector<std::int32_t>{2});
    CHECK(id_buckets_of("a/b/c", 1024) == std::vector<std::int32_t>{882, 448, 274});
    CHECK(id_buckets_of("/x", 1024) == std::vector<std::int32_t>{817, 66});
    CHECK(id_buckets_of("//", 1024) == std::vector<std::int32_t>{918, 690, 66});
    CHECK(id_buckets_of("/b/leaf", 1024) == std::vector<std::int32_t>{849, 185, 66});
    CHECK(id_buckets_of("a//leaf", 1024) == std::vector<std::int32_t>{618, 438, 274});
    CHECK(id_buckets_of("prefab/tower%2F1/Light/x", 1) == std::vector<std::int32_t>{0});
    // Two, three and four bytes for one letter.
    CHECK(id_buckets_of("H\xC3\xBCtte/\xE7\x81\xAF/\xF0\x9F\x8C\xBF", 1024) == std::vector<std::int32_t>{443, 497, 50});
    // Children stand with their building, and everything else by its own name.
    const map_copy copy("yard");
    const auto page = copy.read("pages/ids_0.jsonl");
    const auto lines = split(page, '\n');
    std::map<std::int32_t, std::string> pages;
    const auto start = [](std::int32_t n) {
        return R"({"formatVersion":10,"map":"yard","page":"ids","n":)" + std::to_string(n) + "}\n";
    };
    for (const auto row : std::span(lines).subspan(1, lines.size() - 2)) {
        const std::string name(canonical_inside(canonical_items(row).front()));
        auto group = name;
        for (const std::string building : {"a", "b", "bath", "canopy", "tower"})
            for (const auto& first : {building, "prefab/" + building})
                if (name.starts_with(first + "/"))
                    group = first;
        const auto n = id_buckets_of(group, 8).front();
        pages.try_emplace(n, start(n)).first->second.append(row).append("\n");
    }
    CHECK(pages.size() > 2);
    std::string named;
    for (auto& [n, text] : pages) {
        text.append("{\"end\":true}\n");
        copy.write({"pages/ids_" + std::to_string(n) + ".jsonl", text});
        named.append(R"({"ids":{"n":)").append(std::to_string(n)).append(",\"file\":").append(reference(text));
        named.append("}}\n");
    }
    copy.edit("world.jsonl", {"{\"ids\":{\"n\":0,\"file\":" + reference(page) + "}}\n", named});
    copy.edit("world.jsonl", {"\"idBuckets\":1", "\"idBuckets\":8"});
    const opened split_up(copy);
    folder_budget budget;
    for (const auto row : std::span(lines).subspan(1, lines.size() - 2)) {
        CAPTURE(row);
        const auto cells = canonical_items(row);
        const auto found = split_up.map().find_name(canonical_decoded(cells.front()), budget);
        REQUIRE(std::holds_alternative<std::vector<name_home>>(found));
        std::size_t hits = 0;
        for (const auto& home : std::get<std::vector<name_home>>(found))
            hits += thing_kind_names[static_cast<std::size_t>(home.kind)] == canonical_inside(cells[1]) &&
                    home.square == square_place{number(cells[2]), number(cells[3])} && home.kept == (cells.size() == 5);
        CHECK(hits == 1);
    }
}

TEST_CASE("a region that nobody has built is empty and no fault") {
    const opened folder("fixtures/map/format-10/yard");
    folder_budget budget;
    const auto page = folder.map().region({5, 5}, budget);
    REQUIRE(std::holds_alternative<std::optional<region_page>>(page));
    CHECK_FALSE(std::get<std::optional<region_page>>(page).has_value());
    const auto reach = folder.map().reach({5, 5}, budget);
    REQUIRE(std::holds_alternative<std::optional<reach_page>>(reach));
    CHECK_FALSE(std::get<std::optional<reach_page>>(reach).has_value());
    CHECK(budget.used() == 0);
}

TEST_CASE("the escapes of a save are the only ones that a line may have") {
    const auto hex = [](std::uint32_t unit) {
        std::string text("\\u0000");
        for (std::size_t at = 0; at < 4; ++at)
            text[5 - at] = "0123456789ABCDEF"[unit >> (4 * at) & 15U];
        return text;
    };
    std::size_t differences = 0;
    for (std::uint32_t unit = 0; unit < 0x10000; ++unit) {
        if (unit >= 0xD800 && unit <= 0xDFFF)
            continue;
        const auto escape = hex(unit);
        std::string written;
        json::append_escaped(written, json::unescaped(escape));
        differences += canonical_json("\"" + escape + "\"") != (written == escape);
        if (unit < 0x80) {
            const std::string plain(1, static_cast<char>(unit));
            differences += canonical_json("\"" + plain + "\"") != (written == plain);
        }
    }
    CHECK(differences == 0);
    for (const std::string_view good :
         {R"("\uD83C\uDF33")", R"("\\\b\t\n\f\r")", R"({"heights":"a+b/=="})", "[]", "{}", "[1,[],{\"a\":null}]",
          "0.25", "1E-07", "-0", "0.1", "16777216", "3.4028235E+38", "9223372036854775807"}) {
        CAPTURE(good);
        CHECK(canonical_json(good));
    }
    for (const std::string_view bad : {R"("\uD83C")",
                                       R"("\uDF33")",
                                       R"("\uDF33\uD83C")",
                                       R"("\uD83Cx")",
                                       R"("\u00E")",
                                       R"("\u00e9")",
                                       R"("\/")",
                                       "\"\xc3\xa9\"",
                                       R"("a+b")",
                                       R"({"other":"a+b"})",
                                       "[1, 2]",
                                       " 1",
                                       "1 ",
                                       "[1,]",
                                       "[1",
                                       "1.0",
                                       "1e5",
                                       "01",
                                       "+1",
                                       "0.10",
                                       "1E400",
                                       "100000000000000000000000000000000000000000",
                                       "",
                                       "{\"a\":1}{}",
                                       "nul"}) {
        CAPTURE(bad);
        CHECK_FALSE(canonical_json(bad));
    }
}

TEST_CASE("texts stand in the order of their UTF-16 units") {
    // The units are 0A, 22, 61, 7E, D83C DF33, FF21 and FF21 0061. In UTF-8 the pair would come last.
    constexpr std::array<std::string_view, 8> sorted{R"("")",  R"("\n")",           R"("\u0022")", R"("a")",
                                                     R"("~")", R"("\uD83C\uDF33")", R"("\uFF21")", R"("\uFF21a")"};
    for (std::size_t a = 0; a < sorted.size(); ++a)
        for (std::size_t b = 0; b < sorted.size(); ++b)
            CHECK(canonical_order(sorted[a], sorted[b]) == (a < b ? -1 : a > b ? 1 : 0));
}

TEST_CASE("every page has one form, and another one is refused at its line") {
    using enum folder_fault;
    struct change_row {
        std::string_view map;
        std::string_view file;
        text_change change;
        folder_fault fault;
        std::uint64_t line;
    };
    constexpr std::string_view region = "pages/r_0_-1.region.jsonl";
    constexpr std::string_view reach = "pages/r_0_0.reach.jsonl";
    constexpr std::string_view places = "pages/r_0_-1.places.jsonl";
    constexpr std::string_view ids = "pages/ids_0.jsonl";
    constexpr std::string_view numbers = "pages/numbers_0.jsonl";
    constexpr std::string_view models = "pages/models.jsonl";
    constexpr std::array<change_row, 65> rows{{
        // The head names the format, the map and the place.
        {"yard", region, {"Version\":10", "Version\":11"}, other_version, 1},
        {"yard", region, {"\"yard\"", "\"farm\""}, other_map, 1},
        {"yard", region, {"\"region\"", "\"reach\""}, other_owner, 1},
        {"yard", region, {"\"x\":0", "\"x\":1"}, other_owner, 1},
        {"yard", region, {",\"z\":-1}\n", "}\n"}, malformed, 1},
        {"yard", region, {",\"z\":-1}\n", ",\"z\":-1,\"n\":1}\n"}, malformed, 1},
        {"yard", region, {"{\"end\":true}\n", ""}, cut, 4},
        {"yard", region, {"{\"end\":true}\n", "{\"end\":true}"}, cut, 4},
        // The text has one spelling.
        {"yard", region, {"{\"square\":", "{ \"square\":"}, malformed, 2},
        {"yard", region, {"\n{\"square\":", "\r\n{\"square\":"}, malformed, 1},
        {"yard", region, {"\n{\"square\":", "\n\n{\"square\":"}, malformed, 2},
        {"yard", region, {"[\"ea4b", "[\"EA4B"}, malformed, 2},
        {"yard", region, {"\"x\":0,\"z\":-4", "\"x\":00,\"z\":-4"}, malformed, 2},
        // Members are known, single and in order.
        {"yard", region, {"\"x\":0,\"z\":-4", "\"z\":-4,\"x\":0"}, malformed, 2},
        {"yard", region, {"\"x\":0,\"z\":-4", "\"x\":0,\"x\":0,\"z\":-4"}, malformed, 2},
        {"yard", region, {"\"x\":0,\"z\":-4", "\"x\":0,\"y\":0,\"z\":-4"}, malformed, 2},
        {"yard", region, {"\"ground\":\"92bf", "\"shape\":\"92bf"}, malformed, 2},
        {"yard", region, {"\"92bf", "\"92b"}, malformed, 2},
        {"yard",
         region,
         {R"({"ground":"92bfa5ff01037d5a413587f16d050307","rooms":"6a7ec1c8e139989f5c443d6a711611d3",)"
          R"("paint":"befed4af18ee2ecc009af946e64f2e65"})",
          "{}"},
         malformed,
         2},
        {"yard", region, {",2418]", ",2418,1]"}, malformed, 2},
        // Squares are in range, in their region, single and in order.
        {"yard", region, {"\"x\":0,\"z\":-4", "\"x\":32768,\"z\":-4"}, out_of_range, 2},
        {"yard", region, {"\"x\":0,\"z\":-4", "\"x\":0,\"z\":-9"}, other_owner, 2},
        {"yard", region, {"\"x\":0,\"z\":-4", "\"x\":0,\"z\":-1"}, malformed, 3},
        {"yard", region, {"\"x\":0,\"z\":-1,\"things\"", "\"x\":0,\"z\":-5,\"things\""}, malformed, 3},
        {"yard",
         "pages/r_-1_-1.region.jsonl",
         {"\n{\"square\"", "\n{\"plants\":{\"layer\":1,\"file\":["
                           "\"1549073949dd978498a72641279db01848b7a201f983358b4f582dc7e54e1fcb\",1507]}}\n{\"square\""},
         malformed,
         3},
        {"yard", "pages/r_-1_-1.region.jsonl", {"\"layer\":1", "\"layer\":0"}, out_of_range, 3},
        {"yard", "pages/r_-1_-1.region.jsonl", {"\"layer\":1", "\"layer\":65536"}, out_of_range, 3},
        // What reaches in stands before the names, each in order and from another square.
        {"yard", reach, {"\"tower\",null,0,-1", "\"tower\",null,0,0"}, malformed, 3},
        {"yard", reach, {"\"tower\",null", "\"tower\",[\"a\",\"0\",\"0\"]"}, malformed, 3},
        {"yard", reach, {"2060,-1032,3191", "2060,-1032,2059"}, malformed, 3},
        {"yard", reach, {"[\"in\",0,0,\"light\"", "[\"in\",0,0,\"lamp\""}, malformed, 4},
        {"yard", reach, {"[\"in\",0,0,\"light\"", "[\"in\",0,0,\"marker\""}, malformed, 4},
        {"yard", reach, {"[\"in\",0,0,\"light\"", "[\"on\",0,0,\"light\""}, malformed, 4},
        {"yard", reach, {"\"b/roof\"", "\"b/doorway\""}, malformed, 11},
        {"yard", reach, {"\"b/roof\"", "\"b/barn\""}, malformed, 11},
        // Only the patch of a turned floor has the mark, and only with it a row in its own square.
        {"yard", reach, {"\"turned\"", "\"twisted\""}, malformed, 5},
        {"yard", reach, {"614add6f7c\"", "614add6f7c\",\"turned\""}, malformed, 3},
        {"yard", "pages/r_0_-1.reach.jsonl", {"452ce1\",\"turned\"", "452ce1\""}, malformed, 2},
        {"yard", reach, {"[\"in\",0,0,\"instance\"", "[\"in\",8,0,\"instance\""}, other_owner, 2},
        {"yard",
         reach,
         {"[\"in\",0,0,\"light\"", "[\"ref\",0,0,\"light\",\"a\",0,-1]\n[\"in\",0,0,\"light\""},
         malformed,
         5},
        {"yard", reach, {"{\"end\"", "[\"ref\",0,0,\"storey\",\"a\",0,0]\n{\"end\""}, malformed, 13},
        {"yard",
         reach,
         {"{\"end\"", "[\"ref\",0,0,\"storey\",\"b\",0,1]\n[\"ref\",0,0,\"storey\",\"a\",0,1]\n{\"end\""},
         malformed,
         14},
        {"yard", "pages/r_0_-1.reach.jsonl", {"[\"ledge\",\"0\",\"0\"]", "null"}, malformed, 8},
        {"yard", "pages/r_0_-1.reach.jsonl", {"[\"ledge\",\"0\",\"0\"]", "[\"ledge\",\"0\",\"-0\"]"}, malformed, 8},
        // Places stand by kind and name, and each kind says only what it has.
        {"yard", places, {"\"hearth\"", "\"altar\""}, malformed, 6},
        {"yard", places, {"[\"area\",\"\"", "[\"area\",\"x\""}, malformed, 2},
        {"yard", places, {"\"green\",\"\",null,true", "\"green\",\"\",null,false"}, malformed, 2},
        {"yard", places, {"true,5.5,null", "true,5.5,1"}, malformed, 10},
        {"yard", places, {"[\"playerSpawn\"", "[\"spawnPoint\""}, malformed, 9},
        {"yard", places, {"3.25,0,-4,0,-1", "3.25,0,-4,8,-1"}, other_owner, 6},
        // A name stands once for each kind.
        {"yard", ids, {"[\"a\",\"instance\"", "[\"a\",\"house\""}, malformed, 2},
        {"yard", ids, {"[\"a/deck\"", "[\"a/ceiling\",\"surface\",0,-1]\n[\"a/deck\""}, malformed, 4},
        {"yard", ids, {"[\"a/door-bottom\"", "[\"a/deck\",\"marker\",0,-1]\n[\"a/door-bottom\""}, malformed, 5},
        {"yard", ids, {"0,-1,\"kept\"]", "0,-1,\"gone\"]"}, malformed, 11},
        // A number stands once and on its own page.
        {"yard", numbers, {"[\"102\"", "[\"101\""}, malformed, 3},
        {"yard", numbers, {"[\"102\"", "[\"0102\""}, malformed, 3},
        {"yard", numbers, {"[\"102\"", "[\"4098\""}, other_owner, 3},
        {"yard", numbers, {"[\"101\"", "[\"0\""}, other_owner, 2},
        // Models are assets and then prefabs, each by name.
        {"yard", models, {"[\"asset\",\"deck\"", "[\"asset\",\"doorway\""}, malformed, 3},
        {"yard", models, {"[\"asset\",\"deck\"", "[\"prefab\",\"deck\""}, malformed, 3},
        {"yard", models, {"[\"asset\",\"deck\"", "[\"thing\",\"deck\""}, malformed, 2},
        {"yard", models, {"\"deck\",", "\"deck\",1,"}, malformed, 2},
        {"yard", models, {"\"deck\"", "\"d\\u0065ck\""}, malformed, 2},
        // Order goes by UTF-16 units, so a pair comes before the last units of the plane.
        {"yard", models, {"\"deck\"", "\"\\uFF21\""}, malformed, 3},
        {"yard",
         models,
         {"[\"prefab\",\"hut\"", "[\"asset\",\"\\uFF21\",\"00000000000000000000000000000000\","
                                 "\"00000000000000000000000000000000\"]\n[\"asset\",\"\\uD83C\\uDF33\""},
         malformed,
         7},
    }};
    std::map<std::string_view, map_copy> copies;
    for (const auto& row : rows) {
        CAPTURE(row.file);
        CAPTURE(row.change.to);
        const auto& copy = copies.try_emplace(row.map, row.map).first->second;
        copy.with(row.file, row.change, [&] {
            const auto failure = first_failure(copy, row.file);
            CHECK(failure.fault == row.fault);
            CHECK(folder_path(failure.file) == row.file);
            CHECK(failure.line == row.line);
        });
    }
}

TEST_CASE("a start page of another form needs a rebuild") {
    using enum folder_fault;
    struct change_row {
        text_change change;
        folder_fault fault;
    };
    constexpr std::array<change_row, 22> rows{{
        {{"Version\":10", "Version\":9"}, other_version},
        {{"{\"formatVersion\"", "<<<<<<< HEAD\n{\"formatVersion\""}, rebuild_needed},
        {{"{\"end\":true}\n", ""}, rebuild_needed},
        {{"\"page\":\"world\"", "\"page\":\"models\""}, rebuild_needed},
        {{"{\"idBuckets\":1}\n", ""}, rebuild_needed},
        {{"{\"idBuckets\":1}", "{\"idBuckets\":3}"}, rebuild_needed},
        {{"{\"idBuckets\":1}\n", "{\"idBuckets\":1}\n{\"idBuckets\":1}\n"}, rebuild_needed},
        {{"{\"settings\"", "{\"setting\""}, rebuild_needed},
        {{",3319]}", ",3319],\"more\":1}"}, rebuild_needed},
        {{",3319]", ",0]"}, rebuild_needed},
        {{"{\"region\":{\"x\":0,\"z\":-1", "{\"region\":{\"x\":-1,\"z\":-1"}, rebuild_needed},
        {{"{\"region\":{\"x\":0,\"z\":-1", "{\"region\":{\"x\":-2,\"z\":-1"}, rebuild_needed},
        {{"{\"region\":{\"x\":0,\"z\":0", "{\"region\":{\"x\":4096,\"z\":0"}, rebuild_needed},
        {{"{\"ids\"", "{\"region\":{\"x\":1,\"z\":0}}\n{\"ids\""}, rebuild_needed},
        {{"{\"ids\":{\"n\":0", "{\"ids\":{\"n\":1"}, rebuild_needed},
        {{"{\"numbers\":{\"n\":0", "{\"numbers\":{\"n\":1099511627776"}, rebuild_needed},
        {{"{\"ids\"", "{\"numbers\""}, rebuild_needed},
        {{"\"digest\":\"9eaf", "\"digest\":\"9eag"}, rebuild_needed},
        // A length over the limit is an answer about the file that has it.
        {{",3319]", ",16777217]"}, over_limit},
        {{",730]", ",1048577]"}, over_limit},
        {{",3418]", ",4194305]"}, over_limit},
        {{",590]", ",16777217]"}, over_limit},
    }};
    const map_copy copy("yard");
    for (const auto& row : rows) {
        CAPTURE(row.change.to);
        copy.with("world.jsonl", row.change, [&] {
            const opened folder(copy);
            CHECK(refused(folder.answer).fault == row.fault);
            CHECK((refused(folder.answer).file.kind == folder_kind::world) == (row.fault != over_limit));
            CHECK(folder.budget.used() == 0);
        });
    }
}

TEST_CASE("settings of another form are refused") {
    using enum folder_fault;
    struct change_row {
        text_change change;
        folder_fault fault;
    };
    constexpr std::array<change_row, 21> rows{{
        {{"\"formatVersion\": 10", "\"formatVersion\": 9"}, other_version},
        {{"\"id\": \"yard\"", "\"id\": \"farm\""}, other_map},
        {{"\"squareMetres\": 64", "\"squareMetres\": 32"}, other_version},
        {{"\"regionSquares\": 8", "\"regionSquares\": 16"}, other_version},
        {{"  \"id\"", "\t\"id\""}, malformed},
        {{"  \"id\"", "\"id\""}, malformed},
        {{"\"id\": \"yard\",\n", "\"id\": \"yard\",\r\n"}, malformed},
        {{"\"id\": \"yard\"", "\"id\":\"yard\""}, malformed},
        {{"\"clearanceRules\": []", "\"clearanceRules\": [\n        ]"}, malformed},
        {{"  \"squareMetres\": 64,\n", "  \"squareMetres\": 64,\n  \"squareMetres\": 64,\n"}, malformed},
        {{"  \"squareMetres\": 64,\n  \"regionSquares\": 8,\n", "  \"regionSquares\": 8,\n  \"squareMetres\": 64,\n"},
         malformed},
        {{"  \"squareMetres\": 64,\n", "  \"squareMetres\": 64,\n  \"tileSize\": 64,\n"}, malformed},
        {{"\"numericIdHighWaterMark\": \"117\"", "\"numericIdHighWaterMark\": 117"}, malformed},
        {{"\"numericIdHighWaterMark\": \"117\"", "\"numericIdHighWaterMark\": \"-1\""}, malformed},
        {{"\"numericIdHighWaterMark\": \"117\"", "\"numericIdHighWaterMark\": \"4503599627370496\""}, number_refused},
        {{"\"id\": \"cave-floor\"", "\"id\": \"cave-ceiling\""}, number_refused},
        {{"\"number\": 1", "\"number\": 0"}, out_of_range},
        {{"\"number\": 1", "\"number\": 65536"}, out_of_range},
        {{"\"key\": \"bath/water\"", "\"name\": \"bath/water\""}, malformed},
        {{"\"media\"", "\"bodies\""}, malformed},
        {{"  }\n}\n", "  }\n}\n\n"}, malformed},
    }};
    const map_copy copy("yard");
    for (const auto& row : rows) {
        CAPTURE(row.change.to);
        copy.with("map.json", row.change, [&] {
            const opened folder(copy);
            const auto& failure = refused(folder.answer);
            CHECK(failure.fault == row.fault);
            CHECK(failure.file == folder_file{folder_kind::settings});
            CHECK(folder.budget.used() == 0);
        });
    }
    copy.edit("map.json", {"HighWaterMark\": \"117\"", "HighWaterMark\": \"4503599627370495\""});
    CHECK(opened(copy).map().settings().old_mark() == 4503599627370495);
    copy.edit("map.json", {"4503599627370495", "4503599627370496"});
    CHECK(refused(opened(copy).answer).number == 4503599627370496);
    // A second layer may share neither the number nor the name of the first.
    const auto line = canonical_line(copy.read("map.json"));
    const std::string_view layer = canonical_items(value_of(value_of(line, "foliage"), "layers")).front();
    for (const auto& change : {text_change{"\"number\":1", "\"number\":2"}, {"\"id\":\"moss\"", "\"id\":\"fern\""}}) {
        const map_copy two("yard");
        const auto row = "[" + changed(std::string(layer), change) + "," + std::string(layer) + "]";
        auto text = canonical_line(two.read("map.json"));
        two.save("map.json", indented_form(changed(text, {"[" + std::string(layer) + "]", row})));
        CHECK(refused(opened(two).answer).fault == number_refused);
    }
}

TEST_SUITE_END();
