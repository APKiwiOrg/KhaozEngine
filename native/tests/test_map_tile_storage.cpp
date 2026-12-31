#include "map_test_folder.hpp"
#include "worlddata/map/map_root.hpp"
#include "worlddata/map/map_tile_ceiling.hpp"
#include "worlddata/map/map_tile_hash.hpp"
#include "worlddata/map/map_tile_storage.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <memory>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
namespace fs = std::filesystem;

constexpr map_tile_grid grid{17, 0.5F};

std::string root_name(const fs::path& path) {
    const auto text = path.u8string();
    return {text.begin(), text.end()};
}

} // namespace

TEST_SUITE_BEGIN("map_tiles");

TEST_CASE("tile names use signed shards and reject malformed hashes before building a path") {
    const std::string hash(64, 'a');
    const auto path = map_tile_path("maps", {-17, -16}, hash);
    REQUIRE(std::holds_alternative<fs::path>(path));
    CHECK(std::get<fs::path>(path).generic_string() == "maps/tiles/s_-2_-1/t_-17_-16." + hash + ".json");

    const std::string invalid[] = {std::string(63, 'a'),       std::string(65, 'a'),
                                   std::string(64, 'A'),       std::string(63, 'a') + "g",
                                   std::string(63, 'a') + "/", std::string(63, 'a') + char{0}};
    for (const auto& digest : invalid) {
        const auto invalid_path = map_tile_path("maps", {-17, -16}, digest);
        REQUIRE(std::holds_alternative<refusal>(invalid_path));
        const auto& error = std::get<refusal>(invalid_path);
        CHECK(error.reason == refusal_reason::pinned_content_unavailable);
        CHECK(error.patch_status() == 4);
        CHECK(error.tile_x() == -17);
        CHECK(error.tile_z() == -16);
        CHECK(error.expected_hash().view() == digest);
        CHECK(error.subject_kind().view() == "tile");
        CHECK_FALSE(error.has(refusal_field::path));
    }
}

TEST_CASE("a tile snapshot is size-checked before parsing and hashes the decoded canonical lists") {
    map_trace::scratch_folder folder;
    const auto source = root_name(folder.path);
    constexpr map_tile_coord coord{-1, 0};
    constexpr std::string_view bytes = R"({"spawns":[{"id":"npc","archetypeId":"kind","x":-1}]})";
    const auto decoded = parse_map_tile(bytes, coord, source, "");
    REQUIRE(std::holds_alternative<map_tile_content>(decoded));
    const auto hash = hash_map_tile(std::get<map_tile_content>(decoded).lists);
    REQUIRE(std::holds_alternative<std::string>(hash));
    const auto& digest = std::get<std::string>(hash);

    const auto absent = read_map_tile(source, coord, digest, grid);
    REQUIRE(std::holds_alternative<map_tile_failure>(absent));
    CHECK(std::get<map_tile_failure>(absent).first.reason == refusal_reason::document_tile_read_failed);
    const auto pinned = read_map_tile(source, coord, digest, grid, map_tile_read_mode::pinned);
    REQUIRE(std::holds_alternative<map_tile_failure>(pinned));
    CHECK(std::get<map_tile_failure>(pinned).first.reason == refusal_reason::pinned_content_unavailable);
    CHECK(std::get<map_tile_failure>(pinned).first.patch_status() == 3);

    const auto path = std::get<fs::path>(map_tile_path(source, coord, digest));
    fs::create_directories(path.parent_path());
    {
        std::ofstream file(path, std::ios::binary);
        file << "\xef\xbb\xbf// comment\n" << bytes;
        REQUIRE(static_cast<bool>(file));
    }
    CHECK(std::holds_alternative<map_tile_content>(read_map_tile(source, coord, digest, grid)));
    {
        std::ofstream file(path, std::ios::binary | std::ios::trunc);
        file << R"({"spawns":[{"id":"renamed","archetypeId":"kind","x":-1}]})";
        REQUIRE(static_cast<bool>(file));
    }
    CHECK(std::holds_alternative<map_tile_content>(read_map_tile(source, coord, digest, grid)));
    const auto mismatch = read_map_tile(source, coord, digest, grid, map_tile_read_mode::checked_with_hash);
    REQUIRE(std::holds_alternative<map_tile_failure>(mismatch));
    const auto& failure = std::get<map_tile_failure>(mismatch).first;
    CHECK(failure.reason == refusal_reason::digest_mismatch);
    CHECK(failure.expected_hash().view() == digest);
    CHECK(failure.digest_kind().view() == "tile lists");
    const auto dotted =
        read_map_tile(source + "/absent/..", coord, digest, grid, map_tile_read_mode::checked_with_hash);
    REQUIRE(std::holds_alternative<map_tile_failure>(dotted));
    CHECK(std::get<map_tile_failure>(dotted).first.reason == refusal_reason::digest_mismatch);
    CHECK(std::get<map_tile_failure>(dotted).first.path().view().find("/absent/..") != std::string_view::npos);
    const auto pinned_mismatch = read_map_tile(source, coord, digest, grid, map_tile_read_mode::pinned);
    REQUIRE(std::holds_alternative<map_tile_failure>(pinned_mismatch));
    const auto& pinned_error = std::get<map_tile_failure>(pinned_mismatch).first;
    CHECK(pinned_error.reason == refusal_reason::digest_mismatch);
    CHECK(pinned_error.expected_hash().view() == digest);
    CHECK(pinned_error.digest_kind().view() == "tile content");

    {
        std::ofstream file(path, std::ios::binary | std::ios::trunc);
        file << R"({"placements":[{"numericId":"\uD800"}]})";
        REQUIRE(static_cast<bool>(file));
    }
    const auto raw = read_map_tile(source, coord, digest, grid, map_tile_read_mode::pinned);
    REQUIRE(std::holds_alternative<map_tile_failure>(raw));
    const auto& unavailable = std::get<map_tile_failure>(raw).first;
    CHECK(unavailable.reason == refusal_reason::pinned_content_unavailable);
    CHECK(unavailable.patch_status() == 4);
    CHECK(unavailable.expected_hash().view() == digest);
    CHECK(unavailable.subject_kind().view() == "tile");
    CHECK_FALSE(unavailable.has(refusal_field::field_path));

    fs::resize_file(path, max_map_tile_bytes + 1);
    const auto too_big = read_map_tile(source, coord, digest, grid);
    REQUIRE(std::holds_alternative<map_tile_failure>(too_big));
    const auto& budget = std::get<map_tile_failure>(too_big).first;
    CHECK(budget.reason == refusal_reason::work_capacity_exceeded);
    CHECK(budget.actual_byte_count() == static_cast<std::int64_t>(max_map_tile_bytes + 1));
    CHECK(budget.limit() == static_cast<std::int64_t>(max_map_tile_bytes));
    CHECK(budget.budget().view() == "MaxTileBytes");
}

TEST_CASE("a pinned tile that grows after sizing is refused at its opened length") {
    const map_trace::scratch_folder folder;
    const auto source = root_name(folder.path);
    constexpr map_tile_coord coord{-1, 0};
    constexpr std::string_view bytes = R"({"spawns":[{"id":"npc","archetypeId":"kind","x":-1}]})";
    const auto decoded = parse_map_tile(bytes, coord, source, "");
    REQUIRE(std::holds_alternative<map_tile_content>(decoded));
    const auto hashed = hash_map_tile(std::get<map_tile_content>(decoded).lists);
    REQUIRE(std::holds_alternative<std::string>(hashed));
    const auto& digest = std::get<std::string>(hashed);
    const auto text =
        R"({"formatVersion":9,"id":"ceiling","schemeVersion":1,"tileSize":17,"tiles":[{"x":-1,"z":0,"hash":")" +
        digest + R"("}]})";
    const auto opened = read_map_root(text, {root_form::manifest, {}});
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(opened));
    const auto& root = *std::get<std::shared_ptr<const map_root>>(opened);
    const auto path = std::get<fs::path>(map_tile_path(source, coord, digest));
    fs::create_directories(path.parent_path());
    {
        std::ofstream file(path, std::ios::binary);
        file << bytes;
        REQUIRE(static_cast<bool>(file));
    }
    const auto ceiling = static_cast<std::size_t>(fs::file_size(path));
    {
        std::ofstream file(path, std::ios::binary | std::ios::app);
        file << ' ';
        REQUIRE(static_cast<bool>(file));
    }
    const auto& tile = root.tiles().front();
    REQUIRE(std::holds_alternative<map_tile_content>(read_pinned_tile(root, source, tile)));
    const auto refused = read_pinned_tile(root, source, tile, ceiling);
    REQUIRE(std::holds_alternative<map_tile_failure>(refused));
    const auto& error = std::get<map_tile_failure>(refused).first;
    CHECK(error.reason == refusal_reason::work_capacity_exceeded);
    CHECK(error.actual_byte_count() == static_cast<std::int64_t>(ceiling + 1));
    CHECK(error.limit() == static_cast<std::int64_t>(ceiling));
    CHECK(error.tile_x() == coord.x);
    CHECK(error.tile_z() == coord.z);
}

TEST_SUITE_END();
