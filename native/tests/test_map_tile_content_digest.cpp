#include "map_test_folder.hpp"
#include "worlddata/map/authored_identity.hpp"
#include "worlddata/map/content_digest.hpp"
#include "worlddata/map/map_root.hpp"
#include "worlddata/map/map_tile_storage.hpp"

#include <doctest/doctest.h>

#include <filesystem>
#include <fstream>
#include <memory>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;

map_tile_lists parse_lists(std::string_view json) {
    auto read = parse_map_tile(json, {}, "test", "tile");
    REQUIRE(std::holds_alternative<map_tile_content>(read));
    return std::move(std::get<map_tile_content>(read).lists);
}

std::string save_row(std::string_view directory, map_tile_coord coord, std::string_view text) {
    const auto hash = hash_map_tile(parse_lists(text));
    REQUIRE(std::holds_alternative<std::string>(hash));
    const auto& digest = std::get<std::string>(hash);
    const auto location = map_tile_path(directory, coord, digest);
    REQUIRE(std::holds_alternative<std::filesystem::path>(location));
    const auto& path = std::get<std::filesystem::path>(location);
    std::filesystem::create_directories(path.parent_path());
    std::ofstream file(path, std::ios::binary);
    file << text;
    REQUIRE(static_cast<bool>(file));
    return "{\"x\":" + std::to_string(coord.x) + ",\"z\":" + std::to_string(coord.z) + ",\"hash\":\"" + digest + "\"}";
}

} // namespace

TEST_SUITE_BEGIN("map_tiles");

TEST_CASE("authored content hashes equally as full lists or as one pinned tile at a time") {
    constexpr std::string_view expected = "b9c4b1aebe2cada7804499605f8ae53f134b67f1cd9aab589799b89310d71f59";
    constexpr std::string_view placements = R"("placements":[{"id":"p","kind":"kit","x":-1,"displayName":"label"}])";
    constexpr std::string_view spawns = R"("spawns":[{"id":"npc","archetypeId":"kit","x":17}])";
    constexpr std::string_view players = R"("playerSpawns":[{"id":"start","z":-1}])";
    std::string sculpt = R"({"tileX":-1,"tileZ":0,"deltas":[-0,1e-45)";
    for (int i = 2; i < 1024; ++i)
        sculpt.append(",0");
    sculpt.append("]}");
    std::string document = R"({"formatVersion":9,"id":"example","tileSize":17,)";
    document.append(placements)
        .append(",")
        .append(spawns)
        .append(",")
        .append(players)
        .append(R"(,"terrainOverrides":{"cellSize":0.5,"tiles":[)")
        .append(sculpt)
        .append("]}}");
    const auto loaded = read_map_root(document);
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(loaded));
    const auto whole = hash_map_document_content(*std::get<std::shared_ptr<const map_root>>(loaded));
    REQUIRE(std::holds_alternative<std::string>(whole));
    CHECK(std::get<std::string>(whole) == expected);

    map_trace::scratch_folder folder;
    const auto path = folder.path.u8string();
    const std::string_view directory(reinterpret_cast<const char*>(path.data()), path.size());
    const std::string first = save_row(directory, {0, -1}, std::string("{").append(players).append("}"));
    const std::string next = save_row(
        directory, {-1, 0}, std::string("{").append(placements).append(",\"sculpt\":[").append(sculpt).append("]}"));
    const std::string last = save_row(directory, {1, 0}, std::string("{").append(spawns).append("}"));
    const std::string manifest = R"({"formatVersion":9,"id":"example","tileSize":17,"sculptCellSize":0.5,"tiles":[)" +
                                 last + "," + first + "," + next + "]}";
    const auto indexed = read_map_root(manifest, {.form = root_form::manifest, .feature_types = {}});
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(indexed));
    const auto pinned = hash_pinned_map_content(*std::get<std::shared_ptr<const map_root>>(indexed), directory);
    REQUIRE(std::holds_alternative<std::string>(pinned));
    CHECK(std::get<std::string>(pinned) == expected);
}

TEST_CASE("authored content refuses the first duplicate in traversal order and reports its kind and ID") {
    const auto first = parse_lists(R"({"placements":[{"id":"z","kind":"k"},{"id":"a","kind":"k"}],
                                      "spawns":[{"id":"npc","archetypeId":"k"}]})");
    const auto next = parse_lists(R"({"placements":[{"id":"z","kind":"k"},{"id":"a","kind":"k"}],
                                     "spawns":[{"id":"npc","archetypeId":"k"}]})");
    map_content_digest digest;
    REQUIRE_FALSE(digest.add(first).has_value());
    const auto error = digest.add(next);
    REQUIRE(error.has_value());
    CHECK(error->reason == refusal_reason::identity_duplicate);
    CHECK(error->subject_kind().view() == "placement");
    CHECK(error->entity_id().view() == "z");
    CHECK(std::holds_alternative<refusal>(digest.finish()));
}

TEST_CASE("pinned digest and identity wrap the first diagnostic and retain all tile findings") {
    map_trace::scratch_folder folder;
    const auto path = folder.path.u8string();
    const std::string_view directory(reinterpret_cast<const char*>(path.data()), path.size());
    const std::string stored = save_row(directory, {1, 0}, R"({"spawns":[{"id":"n","archetypeId":"npc","x":1}],
                                                               "playerSpawns":[{"id":"p","z":-1}]})");
    const std::string manifest = R"({"formatVersion":9,"id":"example","tileSize":17,"sculptCellSize":0.5,
        "resolverIdentity":{"payloadVersion":1,"resolverVersion":2},"supportRecipe":"AuthoredBindingsV2","tiles":[)" +
                                 stored + "]}";
    const auto loaded = read_map_root(manifest, {.form = root_form::manifest, .feature_types = {}});
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(loaded));
    const auto& root = *std::get<std::shared_ptr<const map_root>>(loaded);
    const auto content = hash_pinned_map_content(root, directory);
    const auto identity = hash_pinned_map_identity(root, directory, {}, "closure", {"test", 1, "options", 2});

    REQUIRE(std::holds_alternative<map_tile_failure>(content));
    REQUIRE(std::holds_alternative<map_tile_failure>(identity));
    for (const auto* failure : {&std::get<map_tile_failure>(content), &std::get<map_tile_failure>(identity)}) {
        CHECK(failure->first.reason == refusal_reason::document_tile_ownership_mismatch);
        CHECK(failure->first.field_path().view() == "$.spawns[0]");
        CHECK(failure->first.expected_hash().view() == root.tiles()[0].hash);
        CHECK(failure->first.has(refusal_field::patch_status));
        CHECK(failure->first.patch_status() == 4);
        REQUIRE(failure->findings.size() == 2);
        const auto first = failure->findings[0];
        const auto second = failure->findings[1];
        CHECK(first.field_path().view() == "$.spawns[0]");
        CHECK(second.field_path().view() == "$.playerSpawns[0]");
        CHECK(first.position_x() == 1.0);
        CHECK(second.position_z() == -1.0);
        CHECK(second.source_name().view() == "pinned tile");
        CHECK_FALSE(first.has(refusal_field::patch_status));
        CHECK_FALSE(second.has(refusal_field::expected_hash));
    }
}

TEST_SUITE_END();
