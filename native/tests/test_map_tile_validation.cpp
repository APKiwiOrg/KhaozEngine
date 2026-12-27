#include "worlddata/map/map_tile_validation.hpp"

#include <doctest/doctest.h>

#include <cmath>
#include <cstddef>
#include <limits>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>

using namespace khaoz::worlddata::map;

TEST_SUITE_BEGIN("map_tiles");

TEST_CASE("ownership floors binary32 coordinates at and beside a document edge") {
    constexpr map_tile_grid grid{17.0F, 0.5F};
    const float infinity = std::numeric_limits<float>::infinity();
    CHECK(grid.coord_of(17.0F, -17.0F) == map_tile_coord{1, -1});
    CHECK(grid.coord_of(std::nextafter(17.0F, -infinity), std::nextafter(-17.0F, -infinity)) == map_tile_coord{0, -2});
    CHECK(grid.coord_of(std::nextafter(17.0F, infinity), std::nextafter(-17.0F, infinity)) == map_tile_coord{1, -1});
    CHECK(grid.owner_of_sculpt({1, -1}) == map_tile_coord{0, -1});
    CHECK(grid.coord_of(infinity, -infinity) ==
          map_tile_coord{std::numeric_limits<int>::max(), std::numeric_limits<int>::min()});
    CHECK(grid.coord_of(std::numeric_limits<float>::quiet_NaN(), -0.0F) == map_tile_coord{0, 0});
}

TEST_CASE("tile validation retains every finding in managed order with exact identifiers") {
    constexpr auto input = R"({
      "placements":[{"id":"p","kind":"\u2000","scale":-1,"x":17},{"id":"p","kind":"ok","x":1},
                    {"id":null,"kind":"ok"}],
      "spawns":[{"id":"npc","archetypeId":"","z":-1},{"id":"npc","archetypeId":"ok"}],
      "playerSpawns":[{"id":""},{"id":"start"},{"id":"start","x":17}]
    })";
    auto read = parse_map_tile(input, {0, 0}, "test", "file");
    REQUIRE(std::holds_alternative<map_tile_content>(read));
    auto& tile = std::get<map_tile_content>(read);
    tile.lists.sculpt = {{{2, 0}, 0}, {{2, 0}, 0}};
    constexpr auto source = "validation caller source identifier";
    constexpr auto filename = "validation caller tile filename.json";
    const auto checked = validate_map_tile(tile, {17, 0.5F}, std::string(source), std::string(filename));
    read = refusal(refusal_reason::out_of_memory);
    REQUIRE(std::holds_alternative<map_tile_findings>(checked));
    const auto& findings = std::get<map_tile_findings>(checked);
    using reason = refusal_reason;
    struct expected {
        reason why;
        std::string_view path;
        std::string_view kind;
        const char* id;
        int index;
    };
    constexpr expected rows[] = {
        {reason::schema_value_required, "$.placements[0].kind", "placement", "p", 0},
        {reason::value_outside_range, "$.placements[0].scale", "placement", "p", 0},
        {reason::document_tile_ownership_mismatch, "$.placements[0]", "placement", "p", 0},
        {reason::identity_duplicate, "$.placements[1].id", "placement", "p", 1},
        {reason::schema_value_required, "$.placements[2].id", "placement", nullptr, 2},
        {reason::schema_value_required, "$.spawns[0].archetypeId", "spawn", "npc", 0},
        {reason::document_tile_ownership_mismatch, "$.spawns[0]", "spawn", "npc", 0},
        {reason::identity_duplicate, "$.spawns[1].id", "spawn", "npc", 1},
        {reason::schema_value_required, "$.playerSpawns[0].id", "player spawn", "", 0},
        {reason::identity_duplicate, "$.playerSpawns[2].id", "player spawn", "start", 2},
        {reason::document_tile_ownership_mismatch, "$.playerSpawns[2]", "player spawn", "start", 2},
        {reason::document_tile_ownership_mismatch, "$.sculpt[0]", "sculpt tile", nullptr, 0},
        {reason::identity_duplicate, "$.sculpt[1]", "sculpt tile", nullptr, 1},
        {reason::document_tile_ownership_mismatch, "$.sculpt[1]", "sculpt tile", nullptr, 1},
    };
    REQUIRE(findings.size() == sizeof(rows) / sizeof(rows[0]));
    for (std::size_t i = 0; i < findings.size(); ++i) {
        CAPTURE(i);
        const auto& item = findings[i];
        const auto& row = rows[i];
        CHECK(item.reason == row.why);
        CHECK(item.field_path().view() == row.path);
        CHECK(item.subject_kind().view() == row.kind);
        CHECK(item.index() == row.index);
        CHECK(item.has(refusal_field::entity_id) == (row.id != nullptr));
        CHECK(item.has(refusal_field::placement_id) == (row.id != nullptr && row.kind == "placement"));
        if (row.id != nullptr)
            CHECK(item.entity_id().view() == row.id);
        if (row.id != nullptr && row.kind == "placement")
            CHECK(item.placement_id().view() == row.id);
        CHECK(item.source_name().view() == source);
        CHECK(item.path().view() == filename);
        CHECK(item.tile_x() == 0);
        CHECK(item.tile_z() == 0);
    }
    CHECK(findings[1].actual_number() == -1.0);
    CHECK(findings[1].minimum_number() == 0.0);
    CHECK(findings[2].position_x() == 17.0);
    CHECK(findings[6].position_z() == -1.0);
    CHECK(findings[11].position_x() == 32.0);
    CHECK(findings[12].sculpt_tile_x() == 2);
    CHECK(findings[12].sculpt_tile_z() == 0);
}

TEST_SUITE_END();
