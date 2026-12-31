#include "map_loose_pieces.hpp"
#include "map_test_folder.hpp"

#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/map_tile_storage.hpp"
#include "worlddata/map/open_map.hpp"

#include <doctest/doctest.h>

#include <filesystem>
#include <memory>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

struct rejection {
    std::string_view map;
    std::string_view from;
    std::string replacement;
    convert_fault fault;
    std::string_view name;
    std::optional<square_place> square{};
    std::string_view additional_old{};
    std::string_view additional_new{};
    bool truncated = false;
    std::optional<folder_kind> writer_kind{};
};

void check_rejection(const rejection& case_) {
    CAPTURE(case_.map);
    CAPTURE(case_.name);
    const auto path = std::filesystem::path("fixtures/map/maps") / case_.map / "whole.json";
    auto input = canonical_line(read_bytes(path));
    const auto at = input.find(case_.from);
    REQUIRE(at != std::string::npos);
    input.replace(at, case_.from.size(), case_.replacement);
    if (!case_.additional_old.empty()) {
        const auto additional = input.find(case_.additional_old);
        REQUIRE(additional != std::string::npos);
        input.replace(additional, case_.additional_old.size(), case_.additional_new);
    }
    const auto open = open_map::from_memory(input);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(open));
    folder_budget budget;
    const auto answer = convert_folder(*std::get<std::unique_ptr<open_map>>(open), models_of(case_.map), budget);
    const auto* error = std::get_if<convert_failure>(&answer);
    REQUIRE(error != nullptr);
    CHECK(error->fault == case_.fault);
    CHECK(error->name() == case_.name);
    CHECK(error->subject.truncated() == case_.truncated);
    if (case_.square)
        CHECK(error->square == case_.square);
    if (case_.writer_kind) {
        if (const auto writer = error->writer) {
            CHECK(writer->file.kind == case_.writer_kind);
            CHECK(writer->fault == folder_fault::missing_target);
        } else {
            FAIL("the refusal lost the writer's detail");
        }
    }
    CHECK(budget.used() == 0);
}

} // namespace

TEST_SUITE_BEGIN("map_folder_convert");

TEST_CASE("conversion refusals identify the source row") {
    const std::string long_id(240, 'x');
    const auto oversized = std::string(R"("id":"river","displayName":")").append(65'536, 'q').append(R"(","surfaceY")");
    const auto long_spawn = std::string(R"("spawns":[{"id":")")
                                .append(long_id)
                                .append(R"(","archetypeId":"rat","x":2097152,"z":0,"enabled":true,"tags":[]},)");
    for (const rejection& case_ : {
             rejection{"yard", R"("terrain":{"seed":1)", R"("terrain":{"seed":2)", convert_fault::old_height_field,
                       "terrain"},
             rejection{"river", R"("id":"river","surfaceY")", oversized, convert_fault::over_limit, "river"},
             rejection{"river", R"("lattice":{"surfaceId":"floor","slotX":"-1","slotZ":"-1"})",
                       R"("lattice":{"surfaceId":"floor","slotX":"-2","slotZ":"-1"})",
                       convert_fault::missing_outline_patch, "outside-cells--1--1"},
             rejection{"cave",
                       R"("lowerChain":{"id":"back-wall-lower")",
                       R"("lowerChain":{"id":"back-wall-absent")",
                       convert_fault::missing_target,
                       "cave-floor (0,0)",
                       square_place{0, 0},
                       {},
                       {},
                       false,
                       folder_kind::ground},
             rejection{"river", R"("path":"assets/root-a")", R"("path":"/root-a")", convert_fault::unsafe_asset_path,
                       "root-a"},
             rejection{"river", R"("path":"assets/root-a")", R"("path":"assets/../root-a")",
                       convert_fault::unsafe_asset_path, "root-a"},
             rejection{"yard", R"("numericIdHighWaterMark":"117")", R"("numericIdHighWaterMark":"4503599627370496")",
                       convert_fault::old_mark_too_high, "numericIdHighWaterMark"},
             rejection{"yard", R"("id":"post")", R"("id":"crate")", convert_fault::duplicate_name, "crate"},
             rejection{"yard", R"("numericId":"117")", R"("numericId":"116")", convert_fault::duplicate_number,
                       "crate"},
             rejection{"yard", R"("spawns":[)",
                       R"("spawns":[{"id":"outer","archetypeId":"rat","x":2097152,"z":0,"enabled":true,"tags":[]},)",
                       convert_fault::square_out_of_range, "outer", square_place{32768, 0}},
             rejection{"yard",
                       R"("spawns":[)",
                       long_spawn,
                       convert_fault::square_out_of_range,
                       std::string_view(long_id).substr(0, refusal_text::capacity),
                       square_place{32768, 0},
                       {},
                       {},
                       true},
             rejection{"yard", R"("supportBinding":{"kind":"Space","spaceId":"a/room")",
                       R"("supportBinding":{"kind":"Space","spaceId":"bath/pool")", convert_fault::unreadable_source,
                       "crate"},
         })
        check_rejection(case_);
}

TEST_CASE("legacy terrain is refused before a bad asset path") {
    check_rejection({"river",
                     R"("terrain":{"seed":1)",
                     R"("terrain":{"seed":2)",
                     convert_fault::old_height_field,
                     "terrain",
                     {},
                     R"("path":"assets/root-a")",
                     R"("path":"/root-a")"});
}

TEST_CASE("conversion names the tile that vanished from the open source") {
    const map_trace::scratch_folder scratch;
    const auto destination = scratch.path / "tiled";
    std::filesystem::copy("fixtures/map/maps/yard/tiled", destination, std::filesystem::copy_options::recursive);
    const auto path = destination.u8string();
    const std::string directory(path.begin(), path.end());
    const auto opened = open_map::from_folder(directory);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto& map = *std::get<std::unique_ptr<open_map>>(opened);
    const auto lease = map.lease();
    const auto tiles = lease.picture().root->tiles();
    REQUIRE_FALSE(tiles.empty());
    const auto& row = tiles.front();
    const auto stored = map_tile_path(directory, {row.x, row.z}, row.hash);
    REQUIRE(std::holds_alternative<std::filesystem::path>(stored));
    REQUIRE(std::filesystem::remove(std::get<std::filesystem::path>(stored)));

    folder_budget budget;
    const auto result = convert_folder(map, models_of("yard"), budget);
    const auto* failed = std::get_if<convert_failure>(&result);
    REQUIRE(failed != nullptr);
    CHECK(failed->fault == convert_fault::unreadable_source);
    CHECK(failed->kind.view() == "tile");
    auto expected = std::to_string(row.x);
    expected.append(",").append(std::to_string(row.z));
    CHECK(failed->name() == expected);
    CHECK(budget.used() == 0);
}

TEST_SUITE_END();
