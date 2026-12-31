#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_refusal.hpp"
#include "worlddata/map/folder_writing.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <ostream>
#include <string>
#include <string_view>
#include <utility>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

constexpr std::string_view shore_id = R"("shore")";
constexpr std::string_view map_id = R"("forms")";

constexpr std::string_view reach_text = R"({"formatVersion":10,"map":"forms","page":"reach","x":0,"z":0}
["in",0,0,"placement","near",null,-1,0,-200,0,200,100,"00000000000000000000000000000000"]
["ref",0,0,"placement","target",1,0]
["plant",0,0,1,"placement","tree",-1,0,-63,1,20000,2,null]
["back",0,0,"placement","target","instance","building",1,0]
["ref",1,0,"placement","target",2,0]
{"end":true}
)";

std::uint64_t line_of(std::string_view file, std::string_view token, std::size_t after = 0) {
    const auto at = file.find(token, after);
    REQUIRE(at != std::string_view::npos);
    return 1 + static_cast<std::uint64_t>(std::ranges::count(file.substr(0, at), '\n'));
}

void refuses_settings(const std::string& file, std::uint64_t line, folder_fault expected) {
    folder_budget budget;
    try {
        static_cast<void>(folder_settings(folder_bytes_of(file), shore_id, budget));
        FAIL_CHECK("the damaged field was accepted");
    } catch (const folder_refused& failure) {
        CHECK(failure.detail.fault == expected);
        CHECK(failure.detail.file == folder_file{folder_kind::settings});
        CHECK(failure.detail.line == line);
    }
}

} // namespace

TEST_SUITE_BEGIN("map_folder_forms");

TEST_CASE("reach pages lend plant and back rows without imposing save limits") {
    constexpr square_place region{0, 0};
    folder_budget budget;
    const auto page = read_reach_page(folder_bytes_of(reach_text), region, map_id, budget);
    REQUIRE(page.things_of(region).size() == 1);
    REQUIRE(page.names_of(region).size() == 1);
    REQUIRE(page.plants_of(region).size() == 1);
    REQUIRE(page.backs_of(region).size() == 1);
    CHECK(page.plants_of(region).front().bounds.max_x == 20000);
    CHECK(page.backs_of(region).front().source_kind == thing_kind::instance);
    CHECK(page.plants_of({1, 0}).empty());
    CHECK(page.backs_of({1, 0}).empty());
    CHECK(write_reach(region, map_id, page.things, page.names, page.plants, page.backs, budget) == reach_text);
}

TEST_CASE("reach kinds and their keys cannot be repeated or reordered within a square") {
    constexpr square_place region{0, 0};
    const auto plant_at = reach_text.find(R"(["plant",)");
    const auto back_at = reach_text.find(R"(["back",)");
    const auto next = reach_text.find(R"(["ref",1,)");
    REQUIRE(plant_at != std::string_view::npos);
    REQUIRE(back_at != std::string_view::npos);
    REQUIRE(next != std::string_view::npos);
    const auto plant = reach_text.substr(plant_at, back_at - plant_at);
    const auto back = reach_text.substr(back_at, next - back_at);
    for (const auto& bad :
         {std::string(plant) + std::string(plant) + std::string(back), std::string(back) + std::string(plant)}) {
        auto file = std::string(reach_text);
        file.replace(plant_at, next - plant_at, bad);
        folder_budget budget;
        try {
            static_cast<void>(read_reach_page(folder_bytes_of(file), region, map_id, budget));
            FAIL_CHECK("out of order reach rows were accepted");
        } catch (const folder_refused& failure) {
            CHECK(failure.detail.fault == folder_fault::malformed);
            CHECK(failure.detail.file == folder_file{folder_kind::reach, region});
            CHECK(failure.detail.line == 5);
        }
    }
}

TEST_CASE("each rule for a plant or a back row refuses the row that breaks it") {
    struct reach_change {
        std::string_view from;
        std::string_view to;
        /// The line of the refused row. Without one the change is allowed.
        std::uint64_t line = 0;
        folder_fault fault = folder_fault::malformed;
    };
    constexpr std::uint64_t plant = 4, back = 5;
    for (const reach_change& row : {
             reach_change{R"(1,"placement","tree")", R"(0,"placement","tree")"},
             {R"(1,"placement","tree",-1,0,-63,1,20000,2,null)", R"(1,"surface","tree",-1,0,-63,1,20000,2,"mask")"},
             {R"("instance","building")", R"("roofLink","building")"},
             {R"("tree",-1,0,)", R"("tree",0,0,)", plant},
             {R"(1,"placement","tree")", R"(1,"light","tree")", plant},
             {R"(1,"placement","tree")", R"(65536,"placement","tree")", plant, folder_fault::out_of_range},
             {R"(1,"placement","tree")", R"(0,"surface","tree")", plant},
             {"20000,2,null", R"(20000,2,"mask")", plant},
             {R"(1,"placement","tree",-1,0,-63,1,20000,2,null)", R"(1,"surface","tree",-1,0,-63,1,20000,2,"")", plant},
             {R"("placement","tree")", R"("placement","")", plant},
             {"-63,1,20000,2", "-63,1,1E+09,2", plant},
             {"-63,1,20000,2", "-63,1,1e999,2", plant},
             {"-63,1,20000,2", "-63,1,-1,2", plant},
             {"-63,1,20000,2", "-63,1,20000,0", plant},
             {"20000,2,null", "20000,2", plant},
             {R"("building",1,0)", R"("building",0,0)", back},
             {R"("instance","building")", R"("placement","building")", back},
             {R"(["back",0,0,"placement")", R"(["back",0,0,"record")", back},
             {R"(["back",0,0,"placement","target")", R"(["back",0,0,"placement","")", back},
             {R"("instance","building")", R"("instance","")", back},
         }) {
        CAPTURE(row.to);
        const auto file = changed(std::string(reach_text), {row.from, row.to});
        folder_budget budget;
        std::uint64_t line = 0;
        try {
            static_cast<void>(read_reach_page(folder_bytes_of(file), {0, 0}, map_id, budget));
        } catch (const folder_refused& failure) {
            CHECK(failure.detail.fault == row.fault);
            line = failure.detail.line.value_or(0);
        }
        CHECK(line == row.line);
    }
}

TEST_CASE("the optional product grid is stored independently of the square size") {
    const map_copy shore("shore");
    const auto original = canonical_line(shore.read("map.json"));
    folder_budget budget;
    const folder_settings regular(folder_bytes_of(indented_form(original)), shore_id, budget);
    CHECK(regular.tile_size() == 16.0F);
    for (const auto& [number, expected] :
         {std::pair{std::string_view("512"), 512.0F}, std::pair{std::string_view("17"), 17.0F}}) {
        const auto edited =
            changed(original, {R"("regionSquares":8)", R"("regionSquares":8,"tileSize":)" + std::string(number)});
        const folder_settings settings(folder_bytes_of(indented_form(edited)), shore_id, budget);
        CHECK(settings.tile_size() == expected);
        CHECK(settings.walk_digest() == regular.walk_digest());
        CHECK(settings.digest() != regular.digest());
    }
    for (std::string_view number : {"16", "0", "-16", "15.5"}) {
        const auto edited =
            changed(original, {R"("regionSquares":8)", R"("regionSquares":8,"tileSize":)" + std::string(number)});
        const auto file = indented_form(edited);
        refuses_settings(file, line_of(file, R"("tileSize")"),
                         number == "16" ? folder_fault::malformed : folder_fault::out_of_range);
    }
}

TEST_CASE("settings plant bindings name settings surfaces by ordinal id") {
    const map_copy shore("shore");
    const auto original = canonical_line(shore.read("map.json"));
    const auto settings = canonical_object(original);
    const auto layers = canonical_items(canonical_object(settings.at("foliage")).at("layers"));
    REQUIRE_FALSE(layers.empty());
    constexpr std::string_view first =
        R"({"owner":{"scope":"World","kind":"Surface","id":"floor"},"support":{"kind":"Surface","surfaceId":"upper"}})";
    constexpr std::string_view second =
        R"({"owner":{"scope":"World","kind":"Surface","id":"upper"},"support":{"kind":"Surface","surfaceId":"floor"}})";
    const auto with = [&](std::string_view list) {
        std::string extended(layers.front().substr(0, layers.front().size() - 1));
        extended.append(R"(,"ownerSupports":)").append(list).append("}");
        return indented_form(changed(original, {layers.front(), extended}));
    };
    const auto list = std::string("[") + std::string(first) + "," + std::string(second) + "]";
    folder_budget budget;
    const folder_settings accepted(folder_bytes_of(with(list)), shore_id, budget);
    REQUIRE_FALSE(accepted.layers().empty());
    CHECK(canonical_object(accepted.layers().front().row).at("ownerSupports") == list);

    const auto owner_line = [](std::string_view file, std::string_view owner) {
        const auto list_start = file.find(R"("ownerSupports")");
        REQUIRE(list_start != std::string_view::npos);
        return line_of(file, owner, list_start) - 4;
    };
    const auto reversed = with(std::string("[") + std::string(second) + "," + std::string(first) + "]");
    refuses_settings(reversed, owner_line(reversed, R"("id": "floor")"), folder_fault::malformed);
    const auto unknown = with(changed(list, {R"("id":"upper")", R"("id":"unlisted")"}));
    refuses_settings(unknown, owner_line(unknown, R"("id": "unlisted")"), folder_fault::malformed);
}

TEST_SUITE_END();
