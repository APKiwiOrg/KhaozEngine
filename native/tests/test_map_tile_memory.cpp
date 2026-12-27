#include "counted_allocations.hpp"
#include "failing_allocations.hpp"
#include "worlddata/map/content_digest.hpp"
#include "worlddata/map/map_tile_hash.hpp"
#include "worlddata/map/map_tile_validation.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <optional>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
namespace counted = khaoz::test;

constexpr std::size_t heap_fixed = 128 * 1024;
constexpr std::size_t parse_heap_multiple = 8192;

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

TEST_SUITE_END();
