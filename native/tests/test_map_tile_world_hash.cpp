#include "worlddata/map/world_hash.hpp"

#include <doctest/doctest.h>

#include <array>
#include <memory>
#include <ostream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>

using namespace khaoz::worlddata::map;

TEST_SUITE_BEGIN("map_tiles");

TEST_CASE("world composition writes canonical lines and refuses the first unordered pair") {
    std::array tiles{root_tile{4, -3, "first"}, root_tile{-1, 2, "second"}};
    const auto hash = compose_world_hash("root", tiles);
    REQUIRE(std::holds_alternative<std::string>(hash));
    CHECK(std::get<std::string>(hash) == "9a4625535f92147623d32ffaa706b4c782d79c7d1f32fbdae7fa14428fa71267");

    std::swap(tiles[0], tiles[1]);
    const auto unordered = compose_world_hash("root", tiles);
    REQUIRE(std::holds_alternative<refusal>(unordered));
    const auto& error = std::get<refusal>(unordered);
    CHECK(error.reason == refusal_reason::order_invalid);
    CHECK(error.previous_tile_x() == -1);
    CHECK(error.previous_tile_z() == 2);
    CHECK(error.tile_x() == 4);
    CHECK(error.tile_z() == -3);
}

TEST_CASE("world hashing agrees for separately bucketed and embedded content") {
    constexpr std::string_view header = R"({"formatVersion":9,"id":"example","tileSize":17,
      "bounds":{"minX":-100,"minZ":-100,"maxX":100,"maxZ":100})";
    constexpr std::string_view placements = R"("placements":[{"id":"p","kind":"kit","x":-1}])";
    constexpr std::string_view spawns = R"("spawns":[{"id":"npc","archetypeId":"kit","x":17}])";
    constexpr std::string_view players = R"("playerSpawns":[{"id":"start","z":-1}])";
    std::string sculpt = R"({"tileX":-1,"tileZ":0,"deltas":[-0)";
    for (int i = 1; i < 1024; ++i)
        sculpt += ",0";
    sculpt += "]}";
    std::string body(header);
    body.append(",")
        .append(placements)
        .append(",")
        .append(spawns)
        .append(",")
        .append(players)
        .append(R"(,"terrainOverrides":{"cellSize":0.5,"tiles":[)")
        .append(sculpt)
        .append("]}}");
    const auto read = read_map_root(body);
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(read));
    const auto world = hash_map_world(*std::get<std::shared_ptr<const map_root>>(read), root_form::document);
    REQUIRE(std::holds_alternative<std::string>(world));

    const auto tile_hash = [](std::string_view input, map_tile_coord coord) {
        const auto parsed = parse_map_tile(input, coord, "test", "test/tile");
        REQUIRE(std::holds_alternative<map_tile_content>(parsed));
        const auto hash = hash_map_tile(std::get<map_tile_content>(parsed).lists);
        REQUIRE(std::holds_alternative<std::string>(hash));
        return std::get<std::string>(hash);
    };
    const auto composed =
        tile_hash(std::string("{").append(placements).append(",\"sculpt\":[").append(sculpt).append("]}"), {-1, 0});
    const auto npc = tile_hash(std::string("{").append(spawns).append("}"), {1, 0});
    const auto start = tile_hash(std::string("{").append(players).append("}"), {0, -1});
    std::string manifest(header);
    manifest.append(R"(,"schemeVersion":1,"sculptCellSize":0.5,"tiles":[{"x":1,"z":0,"hash":")")
        .append(npc)
        .append(R"("},{"x":-1,"z":0,"hash":")")
        .append(composed)
        .append(R"("},{"x":0,"z":-1,"hash":")")
        .append(start)
        .append(R"("}]})");
    const auto tiled = read_map_root(manifest, {.form = root_form::manifest, .feature_types = {}});
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(tiled));
    const auto indexed = hash_map_world(*std::get<std::shared_ptr<const map_root>>(tiled), root_form::manifest);
    REQUIRE(std::holds_alternative<std::string>(indexed));
    CHECK(std::get<std::string>(indexed) == std::get<std::string>(world));
}

TEST_SUITE_END();
