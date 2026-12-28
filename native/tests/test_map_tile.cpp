#include "map_required.hpp"
#include "worlddata/map/map_root.hpp"
#include "worlddata/map/map_tile_content.hpp"

#include <doctest/doctest.h>

#include <bit>
#include <cstdint>
#include <memory>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
using map_trace::required;

constexpr map_tile_coord coord{-3, 4};
constexpr std::string_view path = "test/tiles/s_-1_0/t_-3_4.hash.json";

map_tile_result parse(std::string_view text) { return parse_map_tile(text, coord, "test", path); }

} // namespace

TEST_SUITE_BEGIN("map_tiles");

TEST_CASE("roots and tiles report managed syntax locations across line endings") {
    struct example {
        std::string_view text;
        std::int64_t line;
        std::int64_t byte;
    };
    constexpr example cases[] = {
        {"//x\r?", 1, 0},        {"//x\n?", 1, 0},      {"//x\r\n?", 1, 0},           {"/* x\ry */?", 0, 9},
        {"/* x\r\ny */?", 1, 4}, {"{\"id\":\r?", 0, 7}, {"{\"id\":// x\r  ?}", 1, 2}, {"{\"id\":\"// x\", \r?}", 0, 15},
    };
    for (const auto& row : cases) {
        CAPTURE(row.text);
        const auto tile = parse(row.text);
        const auto root = read_map_root(row.text);
        REQUIRE(std::holds_alternative<refusal>(tile));
        REQUIRE(std::holds_alternative<refusal>(root));
        for (const auto* detail : {&std::get<refusal>(tile), &std::get<refusal>(root)}) {
            CHECK(detail->reason == refusal_reason::schema_malformed);
            CHECK(detail->has(refusal_field::line_number));
            CHECK(detail->has(refusal_field::byte_position_in_line));
            CHECK(detail->line_number() == row.line);
            CHECK(detail->byte_position_in_line() == row.byte);
        }
    }
}

TEST_CASE("a tile retains typed DTO values in authored order with one text buffer") {
    auto input = std::string(R"({
        "$schema": "example",
        "Placements": [
            {"id":"z","kind":"\u006b","x":-0,"z":1e0,"scale":0.5,"y":2,"yaw":3,
             "tags":["second",null,"first"],"supportBinding":{"kind":"Space","spaceId":"s","referenceY":5,
             "searchBelow":6,"searchAbove":7},"numericId":"9223372036854775807","assetId":"a","displayName":"d"},
            {"id":"a","tags":null}
        ],
        "spawns":[{"id":"npc","archetypeId":"arch","x":2,"z":-4,"enabled":false,"tags":["tag"]}],
        "playerSpawns":[{"id":"player","x":3,"z":4,"yaw":1.5,"enabled":false}],
        "sculpt":[{"tileX":-7,"tileZ":8,"deltas":[-0,1e-45)");
    for (int i = 2; i < 1024; ++i)
        input.append(",0");
    input.append("]}],// allowed\n}");
    input.insert(0, "\xef\xbb\xbf");

    const auto result = parse(input);
    REQUIRE(std::holds_alternative<map_tile_content>(result));
    const auto& content = std::get<map_tile_content>(result);
    CHECK(content.coord == coord);
    const auto& lists = content.lists;
    REQUIRE(required(lists.placements).size() == 2);
    const auto& first = required(required(lists.placements).at(0));
    const auto& second = required(required(lists.placements).at(1));
    CHECK(required(lists.view(first.id)) == "z");
    CHECK(required(lists.view(second.id)) == "a");
    CHECK(required(lists.view(first.kind)) == "k");
    CHECK(std::bit_cast<std::uint32_t>(first.x) == 0x80000000U);
    CHECK(first.z == 1.0F);
    CHECK(first.scale == 0.5F);
    CHECK(required(first.y) == 2.0F);
    CHECK(first.yaw == 3.0F);
    REQUIRE(required(first.tags).size() == 3);
    CHECK(required(lists.view(required(first.tags).at(0))) == "second");
    CHECK_FALSE(lists.view(required(first.tags).at(1)).has_value());
    CHECK(required(lists.view(required(first.tags).at(2))) == "first");
    const auto& binding = required(first.support_binding);
    CHECK(binding.kind == 1);
    CHECK_FALSE(lists.view(binding.surface_id).has_value());
    CHECK(required(lists.view(binding.space_id)) == "s");
    CHECK(required(binding.reference_y) == 5.0F);
    CHECK(required(binding.search_below) == 6.0F);
    CHECK(required(binding.search_above) == 7.0F);
    CHECK(required(first.numeric_id) == INT64_MAX);
    CHECK(required(lists.view(first.asset_id)) == "a");
    CHECK(required(lists.view(first.display_name)) == "d");
    CHECK(second.scale == 1.0F);
    CHECK_FALSE(second.tags.has_value());
    REQUIRE(required(lists.spawns).size() == 1);
    const auto& spawn = required(required(lists.spawns).front());
    CHECK(required(lists.view(spawn.id)) == "npc");
    CHECK(required(lists.view(spawn.archetype_id)) == "arch");
    CHECK(spawn.x == 2.0F);
    CHECK(spawn.z == -4.0F);
    CHECK_FALSE(spawn.enabled);
    CHECK(required(lists.view(required(spawn.tags).at(0))) == "tag");
    REQUIRE(required(lists.player_spawns).size() == 1);
    const auto& player = required(required(lists.player_spawns).front());
    CHECK(required(lists.view(player.id)) == "player");
    CHECK(player.x == 3.0F);
    CHECK(player.z == 4.0F);
    CHECK(player.yaw == 1.5F);
    CHECK_FALSE(player.enabled);
    CHECK(required(player.tags).empty());
    REQUIRE(lists.sculpt.size() == 1);
    CHECK(lists.sculpt.front().coord == map_tile_coord{-7, 8});
    REQUIRE(lists.deltas.size() == 1024);
    CHECK(std::bit_cast<std::uint32_t>(lists.deltas[0]) == 0x80000000U);
    CHECK(std::bit_cast<std::uint32_t>(lists.deltas[1]) == 1U);
}

TEST_CASE("a tile above the size limit is refused before it is read") {
    // The bytes are never written, so nothing but the size can refuse them.
    constexpr auto size = max_map_tile_bytes + 1;
    const auto bytes = std::make_unique_for_overwrite<char[]>(size);
    const auto result = parse_map_tile({bytes.get(), size}, coord, "source", "path");
    REQUIRE(std::holds_alternative<refusal>(result));
    const auto& refused = std::get<refusal>(result);
    CHECK(refused.reason == refusal_reason::work_capacity_exceeded);
    CHECK(refused.budget().view() == "MaxTileBytes");
    CHECK(refused.actual_byte_count() == static_cast<std::int64_t>(size));
    CHECK(refused.limit() == static_cast<std::int64_t>(max_map_tile_bytes));
    CHECK(refused.path().view() == "path");
}

TEST_CASE("the rows of a tile are counted over its four lists before anything is read from one") {
    const auto rows = [](std::size_t count) {
        std::string list;
        list.reserve(count * 3);
        for (std::size_t i = 0; i < count; ++i)
            list += i == 0 ? "{}" : ",{}";
        return list;
    };
    // The doubled list and the rows without a value come second.
    const auto with = [&](std::size_t placements) {
        return R"({"placements":[)" + rows(placements) +
               R"(],"Placements":[{}],"spawns":[{}],"playerSpawns":[{}],"sculpt":[{}],"tags":[1,2]})";
    };
    constexpr auto most = static_cast<std::size_t>(max_map_tile_rows);
    const auto over = parse(with(most - 3));
    REQUIRE(std::holds_alternative<refusal>(over));
    const auto& refused = std::get<refusal>(over);
    CHECK(refused.reason == refusal_reason::work_capacity_exceeded);
    CHECK(refused.budget().view() == "MaxTileRows");
    CHECK(refused.actual_count() == max_map_tile_rows + 1);
    CHECK(refused.limit() == max_map_tile_rows);
    CHECK(refused.tile_x() == coord.x);

    const auto full = parse(with(most - 4));
    REQUIRE(std::holds_alternative<refusal>(full));
    CHECK(std::get<refusal>(full).reason == refusal_reason::schema_member_duplicate);
}

TEST_CASE("a tile reports the first refusal from its syntax schema value and sculpt passes") {
    using reason = refusal_reason;
    struct sample {
        std::string_view input;
        reason why;
        std::string_view field;
    };
    constexpr sample samples[] = {
        {R"({"x":1,])", reason::schema_malformed, ""},
        {"null", reason::schema_object_required, "$"},
        {R"({"unknown":0,"placements":[{"id":"x","ID":"y"}]})", reason::schema_member_duplicate, "$.placements[0]"},
        {R"({"\u00c9t\u00e9":0,"A":0,"\u00e9T\u00c9":1})", reason::schema_member_duplicate, "$"},
        {R"({"\u00c9t\u00e9":0,"A":0,"\u00e9Te":1})", reason::schema_member_unknown, "$.\xc3\x89t\xc3\xa9"},
        {R"({"placements":[{"x":true}],"bad.field":0})", reason::schema_member_unknown, "$['bad.field']"},
        {R"({"placements":[{"supportBinding":{"surfaceId":"x"}}]})", reason::schema_member_missing,
         "$.placements[0].supportBinding.kind"},
        {R"({"placements":[{"supportBinding":{"kind":null}}]})", reason::schema_member_null,
         "$.placements[0].supportBinding.kind"},
        {R"({"$schema":false})", reason::schema_malformed, "$.$schema"},
        {R"({"placements":[{"tags":[12]}]})", reason::schema_malformed, "$.placements[0].tags[0]"},
        {R"({"sculpt":[{"deltas":[0]}],"spawns":[{"enabled":"no"}]})", reason::schema_malformed, "$.spawns[0].enabled"},
        {R"({"sculpt":[{"deltas":[0]}]})", reason::schema_malformed, "$.sculpt[0].deltas"},
        {R"({"sculpt":[{"deltas":null}]})", reason::schema_malformed, "$.sculpt[0].deltas"},
        {R"({"sculpt":null})", reason::schema_malformed, ""},
        {R"({"sculpt":[null,{"deltas":[]}]})", reason::schema_malformed, ""},
        {R"({"placements":[{"numericId":"\uD800"}]})", reason::schema_malformed, ""},
        {R"({"placements":[{"numericId":"0"}]})", reason::value_outside_range, "$"},
    };
    for (const auto& row : samples) {
        CAPTURE(row.input);
        const auto result = parse(row.input);
        REQUIRE(std::holds_alternative<refusal>(result));
        const auto& error = std::get<refusal>(result);
        CHECK(error.reason == row.why);
        CHECK(error.has(refusal_field::field_path) == !row.field.empty());
        CHECK(error.field_path().view() == row.field);
        CHECK(error.source_name().view() == "test");
        CHECK(error.path().view() == path);
        CHECK(error.tile_x() == coord.x);
        CHECK(error.tile_z() == coord.z);
    }
}

TEST_CASE("the whole-map route keeps entity order and replaces repeated sculpt coordinates") {
    std::string root_text = R"({"formatVersion":9,"id":"example",
        "bounds":{"minX":-100,"minZ":-100,"maxX":100,"maxZ":100},
        "placements":[{"id":"b","kind":"kit"},{"id":"a","kind":"kit"}],
        "spawns":[{"id":"s","archetypeId":"arch"}],"playerSpawns":[{"id":"p"}],
        "terrainOverrides":{"cellSize":0.5,"tiles":[)";
    const auto sculpt = [&](std::string_view coords, std::string_view first) {
        root_text.append(coords).append(first);
        for (int i = 1; i < 1024; ++i)
            root_text.append(",0");
        root_text.append("]}");
    };
    sculpt(R"({"tileX":-1,"tileZ":1,"deltas":[)", "1");
    root_text.append(",");
    sculpt(R"({"tileX":2,"tileZ":-1,"deltas":[)", "-0");
    root_text.append(",");
    sculpt(R"({"tileX":-1,"tileZ":1,"deltas":[)", "2");
    root_text.append("]}}");
    const auto root = read_map_root(root_text);
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(root));
    const auto read = read_map_document_lists(*std::get<std::shared_ptr<const map_root>>(root));
    REQUIRE(std::holds_alternative<map_tile_lists>(read));
    const auto& lists = std::get<map_tile_lists>(read);
    REQUIRE(required(lists.placements).size() == 2);
    CHECK(required(lists.view(required(required(lists.placements).at(0)).id)) == "b");
    CHECK(required(lists.view(required(required(lists.placements).at(1)).id)) == "a");
    REQUIRE(required(lists.spawns).size() == 1);
    CHECK(required(lists.view(required(required(lists.spawns).front()).id)) == "s");
    REQUIRE(required(lists.player_spawns).size() == 1);
    CHECK(required(lists.view(required(required(lists.player_spawns).front()).id)) == "p");
    REQUIRE(lists.sculpt.size() == 2);
    CHECK(lists.sculpt[0].coord == map_tile_coord{2, -1});
    CHECK(lists.sculpt[1].coord == map_tile_coord{-1, 1});
    CHECK(std::bit_cast<std::uint32_t>(lists.deltas[lists.sculpt[0].delta_start]) == 0x80000000U);
    CHECK(lists.deltas[lists.sculpt[1].delta_start] == 2.0F);
}

TEST_SUITE_END();
