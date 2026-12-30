#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "map_test_folder.hpp"
#include "worlddata/map/authored_identity.hpp"
#include "worlddata/map/content_digest.hpp"
#include "worlddata/map/map_tile_hash.hpp"
#include "worlddata/map/map_tile_storage.hpp"
#include "worlddata/map/map_tile_validation.hpp"
#include "worlddata/map/world_hash.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <filesystem>
#include <fstream>
#include <memory>
#include <optional>
#include <string>
#include <string_view>
#include <utility>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
namespace counted = khaoz::test;

constexpr std::size_t heap_fixed = std::size_t{128} * 1024;
constexpr std::size_t parse_heap_multiple = 144;

static_assert(sizeof(map_tile_placement) <= 256);
static_assert(sizeof(map_tile_spawn) <= 128);
static_assert(sizeof(map_tile_player_spawn) <= 128);
static_assert(sizeof(map_tile_sculpt) <= 32);
static_assert(sizeof(map_tile_text) <= 16);
static_assert(sizeof(map_tile_finding_row) <= 48);
static_assert(sizeof(std::string) <= 32);

std::string many_rows(std::string_view element, std::size_t count) {
    std::string text = R"({"placements":[)";
    for (std::size_t index = 0; index < count; ++index) {
        if (index != 0)
            text += ',';
        text.append(element);
    }
    return text.append("]}");
}

std::optional<refusal_reason> exercise(std::string_view text) {
    const auto parsed = parse_map_tile(text, {}, "test", "test/tile");
    if (const auto* error = std::get_if<refusal>(&parsed))
        return error->reason;
    const auto& content = std::get<map_tile_content>(parsed);
    const auto valid = validate_map_tile(content, {17, 0.5F}, "test", "tile");
    if (const auto* error = std::get_if<refusal>(&valid))
        return error->reason;
    if (!std::get<map_tile_findings>(valid).empty())
        return std::get<map_tile_findings>(valid).front().reason;
    const auto hashed = hash_map_tile(content.lists);
    if (const auto* error = std::get_if<refusal>(&hashed))
        return error->reason;
    map_content_digest digest;
    if (auto error = digest.add(content.lists))
        return error->reason;
    const auto authored = digest.finish();
    if (const auto* error = std::get_if<refusal>(&authored))
        return error->reason;
    return std::nullopt;
}

constexpr map_tile_grid stored_grid{17, 0.5F};
constexpr map_tile_coord stored_coord{1, 0};
constexpr std::string_view closure = "613dde2af4e2fe48145df70e26ea6bb1137d350c328490e694d98c2c3a3217af";
constexpr authored_options options{"headless", 3, "options", 2};
// No sweep expects this, so a map without a digest cannot pass for a success.
constexpr auto without_digest = refusal_reason::digest_malformed;

std::string folder_name(const std::filesystem::path& path) {
    const auto text = path.u8string();
    return {text.begin(), text.end()};
}

std::string sculpt_row(int tile_x) {
    std::string row = R"({"tileX":)" + std::to_string(tile_x) + R"(,"tileZ":0,"deltas":[1)";
    for (int i = 1; i < 1024; ++i)
        row.append(",0");
    return row.append("]}");
}

std::string save_tile(const std::filesystem::path& folder, std::string_view text) {
    const auto directory = folder_name(folder);
    const auto parsed = parse_map_tile(text, stored_coord, "test", "tile");
    REQUIRE(std::holds_alternative<map_tile_content>(parsed));
    const auto hashed = hash_map_tile(std::get<map_tile_content>(parsed).lists);
    REQUIRE(std::holds_alternative<std::string>(hashed));
    const auto& digest = std::get<std::string>(hashed);
    const auto located = map_tile_path(directory, stored_coord, digest);
    REQUIRE(std::holds_alternative<std::filesystem::path>(located));
    const auto& path = std::get<std::filesystem::path>(located);
    std::filesystem::create_directories(path.parent_path());
    std::ofstream file(path, std::ios::binary);
    file << text;
    REQUIRE(static_cast<bool>(file));
    return digest;
}

std::shared_ptr<const map_root> map_of(std::string_view rest, root_form form) {
    const auto text =
        std::string(R"({"formatVersion":9,"id":"a map with a name too long to stay inside the string",)") +
        R"("tileSize":17,"bounds":{"minX":-8,"minZ":-8,"maxX":40,"maxZ":8},)"
        R"("playableBounds":{"minX":-8,"minZ":-8,"maxX":40,"maxZ":8},)"
        R"("resolverIdentity":{"payloadVersion":1,"resolverVersion":2},)"
        R"("supportRecipe":"AuthoredBindingsV2",)" +
        std::string(rest) + "}";
    const auto read = read_map_root(text, {form, {}});
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(read));
    return std::get<std::shared_ptr<const map_root>>(read);
}

std::optional<refusal_reason> exercise_whole(const map_root& whole) {
    const auto world = hash_map_world(whole, root_form::document);
    if (std::holds_alternative<no_digest>(world))
        return without_digest;
    if (const auto* error = std::get_if<refusal>(&world))
        return error->reason;
    const auto identity = hash_map_document_identity(whole, closure, options);
    if (std::holds_alternative<no_digest>(identity))
        return without_digest;
    if (const auto* error = std::get_if<refusal>(&identity))
        return error->reason;
    return std::nullopt;
}

std::optional<refusal_reason> exercise_stored(std::string_view directory, std::string_view digest,
                                              map_tile_read_mode mode) {
    const auto read = read_map_tile(directory, stored_coord, digest, stored_grid, mode);
    if (const auto* failure = std::get_if<map_tile_failure>(&read))
        return failure->first.reason;
    return std::nullopt;
}

std::optional<refusal_reason> exercise_pinned(const map_root& index, std::string_view directory) {
    constexpr std::array<authored_patch_fact, 1> patches{{{{"surface", 1, 0}, "digest"}}};
    const auto identity = hash_pinned_map_identity(index, directory, patches, closure, options);
    if (std::holds_alternative<no_digest>(identity))
        return without_digest;
    if (const auto* failure = std::get_if<map_tile_failure>(&identity))
        return failure->first.reason;
    return std::nullopt;
}

template <typename Call> void sweep(std::optional<refusal_reason> expected, Call call) {
    REQUIRE(call() == expected);
    bool clean = true;
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto baseline = counted::live_bytes();
                                      const auto failure = call();
                                      clean &= counted::live_bytes() == baseline;
                                      return failure == refusal_reason::out_of_memory;
                                  });
    CHECK(clean);
}

} // namespace

TEST_SUITE_BEGIN("map_tile_allocations");

TEST_CASE("tile decoding and findings stay within a linear live heap bound") {
    const auto check = [](std::string_view text, refusal_reason expected, std::size_t multiple) {
        const auto baseline = counted::live_bytes();
        counted::reset_peak_bytes();
        const auto actual = exercise(text);
        const auto peak = counted::peak_bytes() - baseline;
        const auto remaining = counted::live_bytes();
        CHECK(actual == expected);
        CHECK(static_cast<std::size_t>(peak) <= multiple * text.size() + heap_fixed);
        CHECK(remaining == baseline);
    };
    check(many_rows("0", 2048), refusal_reason::schema_malformed, parse_heap_multiple);
    check(many_rows(R"({"id":"\u0041","kind":"\u96ea","tags":["\u0000","\uD800\uDC00"]})", 2048),
          refusal_reason::identity_duplicate, parse_heap_multiple + 96);

    // One row more than a doubling list holds, so a list that grows takes twice as much.
    check(many_rows("{}", 2049), refusal_reason::schema_value_required, parse_heap_multiple);

    constexpr std::size_t rows = 2048;
    const auto text = many_rows("{}", rows);
    const auto parsed = parse_map_tile(text, {-1, -1}, "test", "tile");
    REQUIRE(std::holds_alternative<map_tile_content>(parsed));
    const auto baseline = counted::live_bytes();
    counted::reset_peak_bytes();
    const auto validated = validate_map_tile(std::get<map_tile_content>(parsed), {17, 0.5F}, "test", "tile");
    const auto peak = counted::peak_bytes() - baseline;
    REQUIRE(std::holds_alternative<map_tile_findings>(validated));
    CHECK(std::get<map_tile_findings>(validated).size() == 3 * rows);
    CAPTURE(peak);
    CAPTURE(text.size());
    CHECK(static_cast<std::size_t>(peak) <= 32 * text.size() + 4096);
}

TEST_CASE("a null document row is refused before reserving the row list") {
    for (const std::string_view member : {"placements", "spawns", "playerSpawns"}) {
        CAPTURE(member);
        for (const auto count : {std::size_t{32}, std::size_t{1024}}) {
            CAPTURE(count);
            std::string text = R"({"formatVersion":9,"id":"map","terrain":{},")";
            text.append(member).append(R"(":[null)");
            for (std::size_t i = 1; i < count; ++i)
                text.append(",null");
            text.append("]}");
            const auto root = read_map_root(text);
            const auto* loaded = std::get_if<std::shared_ptr<const map_root>>(&root);
            REQUIRE(loaded != nullptr);
            const auto start = counted::live_bytes();
            counted::reset_peak_bytes();
            const auto why = exercise_whole(**loaded);
            const auto bytes = counted::peak_bytes() - start;
            CHECK(why == refusal_reason::schema_malformed);
            CHECK(bytes <= 8192);
        }
    }
}

TEST_CASE("tile decoding and both digests release storage after every failed allocation") {
    std::string text = R"({
        "placements":[{"id":"placement\u00E9\u0041","kind":"surface","displayName":"label",
          "y":1.5,"tags":["\uD800\uDC00","long tag within one shared string allocation"],"numericId":"4",
          "supportBinding":{"kind":"Space","spaceId":"room","searchAbove":2}}],
        "spawns":[{"id":"a long spawn ID","archetypeId":"npc","tags":[null,"b","a"]}],
        "playerSpawns":[{"id":"a long player spawn ID","yaw":-0}],
        "sculpt":[{"tileX":0,"tileZ":0,"deltas":[1e-45,-0)";
    for (int i = 2; i < 1024; ++i)
        text.append(",0");
    text.append("]}]}");

    REQUIRE_FALSE(exercise(text).has_value());
    bool clean = true;
    bool completed = false;
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto baseline = counted::live_bytes();
                                      const auto failure = exercise(text);
                                      clean &= (counted::live_bytes() == baseline);
                                      completed |= !failure.has_value();
                                      return failure == refusal_reason::out_of_memory;
                                  });
    CHECK(clean);
    CHECK(completed);

    const auto invalid = many_rows(R"({"id":"duplicate ID with retained text","scale":-1})", 2);
    REQUIRE(exercise(invalid) == refusal_reason::schema_value_required);
    counted::fail_each_allocation([] {},
                                  [&] {
                                      const auto baseline = counted::live_bytes();
                                      const auto failure = exercise(invalid);
                                      clean &= counted::live_bytes() == baseline;
                                      return failure == refusal_reason::out_of_memory;
                                  });
    CHECK(clean);
}

TEST_CASE("tile storage, the world split and both identities release storage after every failed allocation") {
    const std::string patch =
        R"("slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,)"
        R"("heights":"AAAAAAAAAAAAAAAAAAAAAA==","cells":"AAAAAAAAAAA=","presence":"AQAAAAAAAAA=",)"
        R"("cornerDependencies":[],"edgeSubdivisions":[],"records":[]})";
    const auto whole = map_of(
        R"("placements":[{"id":"a placement ID too long to stay inside the string","kind":"k","x":20},{"id":"p","kind":"k"}],)"
        R"("spawns":[{"id":"npc","archetypeId":"k","x":-1}],"playerSpawns":[{"id":"start","z":-1}],)"
        R"("terrainOverrides":{"cellSize":0.5,"tiles":[)" +
            sculpt_row(2) +
            R"(]},"surfaces":[{"id":"a","frame":{"cellUnitMetres":{"numerator":1,"denominator":1},)"
            R"("heightUnitMetres":{"numerator":1,"denominator":1},"rowDirection":"PositiveZ",)"
            R"("datum":"WorldY0"},"role":"SupportFloor","presencePolicy":"Native","semanticSha256":")" +
            std::string(64, 'a') + R"("}],"surfacePatches":[{"key":{"surfaceId":"a","slotX":"0",)" + patch + "]",
        root_form::document);
    sweep({}, [&] { return exercise_whole(*whole); });

    const map_trace::scratch_folder folder;
    const auto directory = folder_name(folder.path);
    const auto good =
        save_tile(folder.path, std::string(R"({"placements":[{"id":"p","kind":"k","x":20,"tags":["t"]}],)") +
                                   R"("sculpt":[)" + sculpt_row(2) + "]}");
    const auto misplaced =
        save_tile(folder.path, R"({"spawns":[{"id":"a spawn outside its tile","archetypeId":"k"}]})");
    const std::string absent(64, 'b');
    for (const auto mode : {map_tile_read_mode::checked_with_hash, map_tile_read_mode::pinned}) {
        const auto pinned = mode == map_tile_read_mode::pinned;
        sweep({}, [&] { return exercise_stored(directory, good, mode); });
        // A pinned read leaves ownership to the pinned digest below, which checks it after the hash.
        const auto ownership = pinned ? std::nullopt : std::optional{refusal_reason::document_tile_ownership_mismatch};
        sweep(ownership, [&] { return exercise_stored(directory, misplaced, mode); });
        sweep(pinned ? refusal_reason::pinned_content_unavailable : refusal_reason::document_tile_read_failed,
              [&] { return exercise_stored(directory, absent, mode); });
    }
    for (const auto& [digest, expected] :
         {std::pair{good, std::optional<refusal_reason>{}},
          std::pair{misplaced, std::optional{refusal_reason::document_tile_ownership_mismatch}}}) {
        const auto index =
            map_of(R"("sculptCellSize":0.5,"schemeVersion":1,"tiles":[{"x":1,"z":0,"hash":")" + digest + R"("}])",
                   root_form::manifest);
        sweep(expected, [&] { return exercise_pinned(*index, directory); });
    }
}

TEST_SUITE_END();
