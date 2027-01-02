#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_scene_window_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/scene_acquisition.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <string>
#include <string_view>
#include <vector>

namespace {

using namespace map_scene_trace;

constexpr std::string_view far_patch = R"({"surfaceId":"far","slotX":"20","slotZ":"0"})";
constexpr std::string_view whole_wall =
    R"({"type":"strip","id":"far-wall","lowerChain":{"id":"far-low","anchor":{"surfaceId":"floor","slotX":"0",)"
    R"("slotZ":"0"}},"upperChain":{"id":"far-high","anchor":{"surfaceId":"far-vault","slotX":"20","slotZ":"0"}},)"
    R"("facing":2,"materialId":1})";

std::string named(std::string_view id) {
    return R"({"id":")" + std::string(id) + R"(","anchor":)" + std::string(far_patch) + "}";
}

std::string wall(std::string_view id, std::string_view lower, std::string_view upper) {
    return R"({"type":"strip","id":")" + std::string(id) + R"(","lowerChain":)" + named(lower) + R"(,"upperChain":)" +
           named(upper) + R"(,"facing":2,"materialId":1})";
}

std::string line(std::string_view id, int height) {
    const auto corner = [&](std::string_view x) {
        return R"({"vertex":{"surfaceId":"floor","address":{"x":")" + std::string(x) +
               R"(","z":"0","d":1}},"heightUnits":)" + std::to_string(height) + "}";
    };
    return R"({"type":"chain","id":")" + std::string(id) + R"(","kind":1,"sourcePatch":null,"vertices":[)" +
           corner("1") + "," + corner("3") + "]}";
}

std::string stairs(std::string_view id, std::string_view carrier) {
    return R"({"type":"link","id":")" + std::string(id) + R"(","upperSpace":)" + named("world") + R"(,"lowerSpace":)" +
           named("world") + R"(,"openings":[],"portals":[],"geometryOwners":[)" + named(carrier) + "]}";
}

struct damage {
    std::string_view name;
    std::string records;
    std::vector<std::string_view> broken;
};

std::vector<damage> damages() {
    const auto whole = std::string(whole_wall) + ",";
    return {{"None", whole, {}},
            {"NoWall", "", {}},
            {"WallOfItself", wall("far-wall", "far-wall", "far-wall") + ",", {"far-wall"}},
            {"WallsOfEachOther",
             wall("far-wall", "far-wall-2", "far-wall-2") + "," + wall("far-wall-2", "far-wall", "far-wall") + ",",
             {"far-wall", "far-wall-2"}},
            {"StairsOnALink",
             stairs("far-stairs", "far-steps") + "," + stairs("far-steps", "far-edge") + "," + whole,
             {"far-stairs", "far-steps"}},
            {"WallOnARoom", wall("far-wall", "world", "world") + ",", {"far-wall"}}};
}

/// The public map "ledge" with these records in the place of the wall of its far patch, beside a whole wall over the
/// shore. A window over the shore reads that patch for the space around the shore alone.
std::string damaged(const std::string& records) {
    auto text = map_trace::bytes_of("fixtures/map/maps/ledge/whole.json");
    const auto at = text.find(whole_wall);
    REQUIRE(at != std::string::npos);
    return text.replace(at, whole_wall.size(),
                        records + wall("rail", "rail-low", "rail-high") + "," + line("rail-high", 350) + "," +
                            line("rail-low", 100));
}

} // namespace

TEST_CASE("a window leaves out the broken record alone and the window over its patch holds it" *
          doctest::test_suite("map_scene_acquisition_seeds")) {
    const auto rows = map_session::lines_of("fixtures/map/scene-windows-damaged-names.tsv");
    auto next = rows.begin();
    for (const auto& made : damages()) {
        const auto map = map_trace::opened(open_map::from_memory(damaged(made.records)));
        const auto generation = capture(*map, "ledge");
        for (const bool over : {false, true}) {
            REQUIRE(next != rows.end());
            const auto row = map_prefab_inventory_trace::columns<51>(*next++, '\t');
            CAPTURE(row[2]);
            REQUIRE(row[2] == std::string(made.name) + (over ? "Over" : "Beside"));
            const auto answer = acquire_scene(*map, generation, window_scope(row).value);
            compare_witness(answer, row);
            REQUIRE(answer.scene);
            compare_product(*answer.scene, row);
            const auto view = answer.scene->surface_view();
            CHECK(std::ranges::count_if(made.broken, [&](std::string_view id) {
                      return std::ranges::any_of(view.records,
                                                 [&](const auto& record) { return record.reference.id == id; });
                  }) == (over ? std::ssize(made.broken) : 0));
        }
    }
    CHECK(next == rows.end());
}
