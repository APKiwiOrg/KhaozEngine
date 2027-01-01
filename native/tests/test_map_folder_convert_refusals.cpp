#include "map_loose_pieces.hpp"
#include "map_test_folder.hpp"

#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/map_tile_storage.hpp"
#include "worlddata/map/open_map.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <filesystem>
#include <fstream>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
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
    /// The kind and the name of what is missing.
    std::pair<std::string_view, std::string_view> target{};
    std::string_view kind{};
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
    if (!case_.kind.empty())
        CHECK(error->kind.view() == case_.kind);
    CHECK(error->subject.truncated() == case_.truncated);
    const auto target = error->target.value_or(check_target{});
    CHECK(target.kind.view() == case_.target.first);
    CHECK(target.name.view() == case_.target.second);
    if (case_.square)
        CHECK(error->square == case_.square);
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
             rejection{"river",
                       R"("lattice":{"surfaceId":"floor","slotX":"-1","slotZ":"-1"})",
                       R"("lattice":{"surfaceId":"floor","slotX":"-2","slotZ":"-1"})",
                       convert_fault::missing_outline_patch,
                       "outside-cells--1--1",
                       {},
                       {},
                       {},
                       false,
                       {"patch", "floor (-2,-1)"}},
             rejection{"cave",
                       R"("lowerChain":{"id":"back-wall-lower")",
                       R"("lowerChain":{"id":"back-wall-absent")",
                       convert_fault::missing_target,
                       "back-wall",
                       square_place{0, 0},
                       {},
                       {},
                       false,
                       {"record", "back-wall-absent"},
                       "record"},
             rejection{"river", R"("path":"assets/root-a")", R"("path":"/root-a")", convert_fault::unsafe_asset_path,
                       "root-a"},
             rejection{"river", R"("path":"assets/root-a")", R"("path":"assets/../root-a")",
                       convert_fault::unsafe_asset_path, "root-a"},
             rejection{"yard", R"("numericIdHighWaterMark":"117")", R"("numericIdHighWaterMark":"4503599627370496")",
                       convert_fault::old_mark_too_high, "numericIdHighWaterMark"},
             rejection{"yard", R"("id":"post")", R"("id":"crate")", convert_fault::duplicate_name, "crate"},
             rejection{
                 "yard",
                 R"("regions":[)",
                 R"("regions":[{"name":null,"shape":{"type":"disc","centerX":1,"centerZ":1,"radius":1},"tags":[]},)",
                 convert_fault::unreadable_source,
                 "regions[0]",
                 {},
                 {},
                 {},
                 false,
                 {},
                 "area"},
             rejection{"yard",
                       R"("scale":1.2,"tags":[])",
                       R"("scale":1.2,"tags":null)",
                       convert_fault::unreadable_source,
                       "b/deck",
                       {},
                       {},
                       {},
                       false,
                       {},
                       "Placement"},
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
             rejection{"yard",
                       R"("ownerSupports":[])",
                       R"("ownerSupports":[{"owner":{"scope":"World","kind":"Placement","id":"post"},)"
                       R"("support":{"kind":"Surface","surfaceId":"gone"}}])",
                       convert_fault::missing_target,
                       "moss Placement post",
                       square_place{-1, -1},
                       {},
                       {},
                       false,
                       {"surface", "gone"},
                       "plantOwner"},
             rejection{"yard",
                       R"("numericId":"117","assetId":"item")",
                       R"("numericId":"117","assetId":"cloud")",
                       convert_fault::missing_target,
                       "post",
                       square_place{-1, -1},
                       {},
                       {},
                       false,
                       {"asset", "cloud"},
                       "placement"},
             rejection{"yard", R"("supportBinding":{"kind":"Space","spaceId":"a/room")",
                       R"("supportBinding":{"kind":"Space","spaceId":"bath/pool")", convert_fault::unreadable_source,
                       "crate"},
         })
        check_rejection(case_);
}

TEST_CASE("a row that names nothing is refused with its own name and the missing one") {
    struct lost {
        std::string_view kind;
        std::string_view name;
        std::string_view from;
        std::string_view to;
        std::string_view missing_kind;
        std::string_view missing_name = "gone";
    };
    for (
        const lost& row : {
            lost{"attachment", "gone", R"("attachments":[{"placementId":"b/deck")",
                 R"("attachments":[{"placementId":"gone")", "placement"},
            lost{"attachment", "b/deck Light gone", R"("resourceId":"glow-light")", R"("resourceId":"gone")",
                 "resource"},
            lost{"storey", "added", R"("storeys":[)",
                 R"("storeys":[{"payloadVersion":1,"id":"added","name":"","instanceId":"gone"},)", "instance"},
            lost{"roofGroup", "shared-huts", R"("rooms":[{"scope":"World","kind":"Record","id":"a/room"})",
                 R"("rooms":[{"scope":"World","kind":"Record","id":"a/gone"})", "record", "a/gone"},
            lost{"roofLink", "b/roof-link", R"("roof":{"scope":"World","kind":"Placement","id":"b/roof"})",
                 R"("roof":{"scope":"World","kind":"Placement","id":"gone"})", "placement"},
            lost{"light", "b/lamp", R"("owner":{"scope":"World","kind":"Placement","id":"b/doorway"})",
                 R"("owner":{"scope":"World","kind":"Placement","id":"gone"})", "placement"},
            lost{"roof", "gone", R"("roofs":[{"scope":"World","kind":"Placement","id":"b/roof"})",
                 R"("roofs":[{"scope":"World","kind":"Placement","id":"gone"})", "placement"},
            lost{
                "plantOwner", "gone", R"("ownerSupports":[])",
                R"("ownerSupports":[{"owner":{"scope":"World","kind":"Placement","id":"gone"},"support":{"kind":"Surface","surfaceId":"ledge"}}])",
                "placement"},
            lost{
                "plantMask", "added", R"("exceptionMasks":[])",
                R"("exceptionMasks":[{"id":"added","owner":{"scope":"World","kind":"Placement","id":"gone"},"support":{"kind":"Surface","surfaceId":"ledge"},"kind":"Solid","footprint":{"minX":-1,"minZ":-1,"maxX":1,"maxZ":1}}])",
                "placement"},
            lost{"patch", "gone (0,0)", R"({"key":{"surfaceId":"cave-ceiling")", R"({"key":{"surfaceId":"gone")",
                 "surface"},
        })
        check_rejection({"yard",
                         row.from,
                         std::string(row.to),
                         convert_fault::missing_target,
                         row.name,
                         {},
                         {},
                         {},
                         false,
                         {row.missing_kind, row.missing_name},
                         row.kind});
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

TEST_CASE("ground and scatter that only format 9 generates are refused by name") {
    std::string deltas = "0.25";
    for (int cell = 1; cell < 1024; ++cell)
        deltas.append(",0");
    const auto overrides = [](std::string_view cell_size, std::string_view tiles) {
        return R"("terrainOverrides":{"cellSize":)" + std::string(cell_size) + R"(,"tiles":[)" + std::string(tiles) +
               R"(]},"placements":[)";
    };
    struct generated {
        std::string_view from;
        std::string to;
        std::string_view kind;
        std::string_view name;
    };
    for (const auto& row : {
             generated{R"("placements":[)", overrides("1", ""), "settings", "sculptCellSize"},
             generated{R"("placements":[)", overrides("0.5", R"({"tileX":0,"tileZ":0,"deltas":[)" + deltas + "]}"),
                       "sculpt", ""},
             generated{R"("exclusions":[])",
                       R"("exclusions":[{"shape":{"type":"disc","centerX":1,"centerZ":1,"radius":1}}])", "settings",
                       "exclusions"},
         })
        check_rejection(
            {"yard", row.from, row.to, convert_fault::old_height_field, row.name, {}, {}, {}, false, {}, row.kind});
}

TEST_CASE("a page whose records are not those of its patch is no source") {
    const map_trace::scratch_folder scratch;
    std::filesystem::copy("fixtures/map/maps/yard/tiled", scratch.path / "tiled",
                          std::filesystem::copy_options::recursive);
    const auto root = scratch.path / "tiled/map.json";
    const auto pages = scratch.path / "tiled/tiles/surfaces";
    const auto save = [](const std::filesystem::path& path, std::string_view text) {
        std::ofstream file(path, std::ios::binary);
        file << text;
        REQUIRE(file.good());
    };
    const auto hash = [](std::string_view text) {
        return hex_text(khaoz::worlddata::sha256(std::as_bytes(std::span(text))));
    };
    /// Gives a page another content under its own hash, and tells the old hash and the new one.
    const auto edit = [&](const std::filesystem::path& folder, std::string_view from, std::string_view to) {
        for (const auto& entry : std::filesystem::directory_iterator(folder)) {
            auto text = read_bytes(entry.path());
            if (text.find(from) == std::string::npos)
                continue;
            text = changed(std::move(text), {from, to});
            const auto next = hash(text);
            save(folder / (next + ".json"), text);
            return std::pair{entry.path().stem().string(), next};
        }
        FAIL("no page holds the text");
        return std::pair<std::string, std::string>{};
    };
    const auto [old_index, new_index] =
        edit(pages / "i", R"("recordIds":["beside-outline"])", R"("recordIds":["another-outline"])");
    const auto [old_directory, new_directory] = edit(pages / "d", old_index, new_index);
    save(root, changed(read_bytes(root), {old_directory, new_directory}));

    const auto path = (scratch.path / "tiled").u8string();
    const auto opened = open_map::from_folder(std::string(path.begin(), path.end()));
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    folder_budget budget;
    const auto answer = convert_folder(*std::get<std::unique_ptr<open_map>>(opened), models_of("yard"), budget);
    const auto* failure = std::get_if<convert_failure>(&answer);
    REQUIRE(failure != nullptr);
    CHECK(failure->fault == convert_fault::unreadable_source);
    CHECK(failure->kind.view() == "patch");
    CHECK(failure->name() == "ledge");
}

TEST_CASE("a patch that grows over its limit with the outlines that move into it is refused") {
    const auto outlines = [](std::string_view name) {
        std::string cells = "0";
        for (int cell = 1; cell < 4096; ++cell)
            cells.append(",").append(std::to_string(cell));
        std::string rows;
        for (int row = 10; row < 40; ++row)
            rows.append(rows.empty() ? "" : ",")
                .append(R"({"type":"footprint","id":")")
                .append(name)
                .append(std::to_string(row))
                .append(R"(","space":{"id":"exterior","anchor":{"surfaceId":"exterior","slotX":"0","slotZ":"0"}},)"
                        R"("lattice":{"surfaceId":"ledge","slotX":"-1","slotZ":"0"},"slotCells":[)")
                .append(cells)
                .append(R"(],"lower":{"kind":0,"surfaceId":"ledge","opening":null},)"
                        R"("upper":{"kind":3,"surfaceId":null,"opening":null}})");
        return rows;
    };
    auto map = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
    for (const auto& [slot, name] : {std::pair{"-1", "own-"}, std::pair{"0", "a-coming-"}}) {
        const auto patch = map.find(R"({"key":{"surfaceId":"ledge","slotX":")" + std::string(slot) + "\"");
        REQUIRE(patch != std::string::npos);
        constexpr std::string_view records = R"("records":[)";
        const auto at = map.find(records, patch) + records.size();
        map.insert(at, outlines(name) + (map[at] == ']' ? "" : ","));
    }
    const auto opened = open_map::from_memory(map);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    folder_budget budget;
    const auto answer = convert_folder(*std::get<std::unique_ptr<open_map>>(opened), models_of("yard"), budget);
    const auto* failure = std::get_if<convert_failure>(&answer);
    REQUIRE(failure != nullptr);
    CHECK(failure->fault == convert_fault::over_limit);
    CHECK(failure->kind.view() == "patch");
    CHECK(failure->name() == "ledge");
    CHECK(failure->square == square_place{-1, -1});
}

TEST_SUITE_END();
