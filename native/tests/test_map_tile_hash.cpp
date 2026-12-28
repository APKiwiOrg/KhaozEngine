#include "map_required.hpp"
#include "worlddata/map/map_tile_hash.hpp"

#include <doctest/doctest.h>

#include <ostream>
#include <string>
#include <string_view>
#include <variant>

using namespace khaoz::worlddata::map;
using map_trace::required;

TEST_SUITE_BEGIN("map_tiles");

TEST_CASE("the tile hash matches compact managed serialization and manifest verification") {
    std::string input = R"({
        "$schema":"annotation",
        "placements":[{"id":"\uE000","kind":"k","x":-0,"z":1e0,"y":null,"tags":["z","a",null],
                       "supportBinding":{"kind":"space","spaceId":"hall","referenceY":2},
                       "numericId":"9223372036854775807","assetId":"res","displayName":"label"},
                      {"id":"\uD800\uDC00","kind":"s","x":2,"yaw":1.50}],
        "spawns":[{"id":"s2","archetypeId":"two"},{"id":"s1","archetypeId":"one","enabled":false}],
        "playerSpawns":[{"id":"p2","enabled":false,"tags":null},{"id":"p1"}],
        "sculpt":[)";
    const auto add_sculpt = [&](std::string_view header) {
        input.append(header);
        for (int i = 2; i < 1024; ++i)
            input.append(",0");
        input.append("]}");
    };
    add_sculpt(R"({"tileX":1,"tileZ":1,"deltas":[-0,1e-45)");
    input += ',';
    add_sculpt(R"({"tileX":2,"tileZ":-1,"deltas":[-0,1e-45)");
    input += ',';
    add_sculpt(R"({"tileX":-1,"tileZ":1,"deltas":[-0,1e-45)");
    input.append("]}");

    const auto parsed = parse_map_tile(input, {-1, 2}, "test", "test/tile");
    REQUIRE(std::holds_alternative<map_tile_content>(parsed));
    const auto& tile = std::get<map_tile_content>(parsed);
    constexpr std::string_view expected = "295e6c8b3740a8553db948eb7525897dc3cb6ad4cfd7f2c730d108370c7e87cc";
    const auto hash = hash_map_tile(tile.lists);
    REQUIRE(std::holds_alternative<std::string>(hash));
    CHECK(std::get<std::string>(hash) == expected);
    CHECK_FALSE(verify_map_tile_hash(tile, expected, "test", "test/tile").has_value());

    const auto mismatch = required(verify_map_tile_hash(tile, std::string(64, 'a'), "test", "test/tile"));
    CHECK(mismatch.reason == refusal_reason::digest_mismatch);
    CHECK(mismatch.tile_x() == -1);
    CHECK(mismatch.tile_z() == 2);
    CHECK(mismatch.actual_hash().view() == expected);
    CHECK(mismatch.expected_hash().view() == std::string(64, 'a'));
    CHECK(mismatch.digest_kind().view() == "tile lists");
    CHECK(mismatch.source_name().view() == "test");
    CHECK(mismatch.path().view() == "test/tile");
}

TEST_SUITE_END();
