#include "map_folder_checks.hpp"
#include "map_painted_ground.hpp"

#include "worlddata/map/filled.hpp"
#include "worlddata/map/folder_check_rooms.hpp"
#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/map_expansion.hpp"
#include "worlddata/map/open_map.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <map>
#include <memory>
#include <ostream>
#include <string>
#include <string_view>
#include <tuple>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

/// A room with an upright outline, in metres to the east and to the south of the origin.
struct made_room {
    std::string id;
    std::int32_t min_x;
    std::int32_t min_z;
    std::int32_t max_x;
    std::int32_t max_z;
    std::string parent = "outside";
    /// The patch in which its records stand, by its slot to the east.
    std::int32_t home = 0;
};

std::string room_name(const std::string& id, std::int32_t home) {
    return R"({"id":")" + id + R"(","anchor":)" + patch_key("ground", home, 0) + "}";
}

std::string space_row(const std::string& id, const std::string& kind_and_parent) {
    return R"({"type":"space","id":")" + id + R"(","kind":)" + kind_and_parent +
           R"(,"aliasOf":null,"domainTags":[],"walls":[],"portals":[],"links":[]})";
}

/// Level ground of so many squares, all of it outside, with these rooms on it.
std::string town(std::int32_t width, std::int32_t depth, const std::vector<made_room>& rooms) {
    std::map<std::pair<std::int32_t, std::int32_t>, std::map<std::string, std::string>> records;
    std::map<std::string, std::int32_t, std::less<>> homes{{"outside", 0}};
    for (const auto& room : rooms)
        homes.emplace(room.id, room.home);
    records[{0, 0}].emplace("outside", space_row("outside", R"(1,"parent":null)"));
    std::string cells;
    for (std::int32_t cell = 0; cell < square_metres * square_metres; ++cell)
        cells.append(cells.empty() ? "" : ",").append(std::to_string(cell));
    for (std::int32_t x = 0; x < width; ++x)
        for (std::int32_t z = 0; z < depth; ++z) {
            const auto id = "ground-" + std::to_string(x) + "-" + std::to_string(z);
            records[{x, z}].emplace(id, R"({"type":"footprint","id":")" + id + R"(","space":)" +
                                            room_name("outside", 0) + ",\"lattice\":" + patch_key("ground", x, z) +
                                            ",\"slotCells\":[" + cells +
                                            R"(],"lower":{"kind":0,"surfaceId":"ground","opening":null},)"
                                            R"("upper":{"kind":3,"surfaceId":null,"opening":null}})");
        }
    for (const auto& room : rooms) {
        const auto parent = room_name(room.parent, homes.at(room.parent));
        const auto edge = [](std::string_view name, std::int32_t at) {
            return "\"" + std::string(name) + "\":\"" + std::to_string(at) + "\"";
        };
        auto& rows = records[{room.home, 0}];
        rows.emplace(room.id, space_row(room.id, R"(2,"parent":)" + parent));
        rows.emplace(room.id + "-outline",
                     R"({"type":"prism","id":")" + room.id + R"(-outline","payloadVersion":1,"space":)" +
                         room_name(room.id, room.home) + R"(,"parent":)" + parent +
                         R"(,"instanceId":"","storeyId":"one","footprint":{"frame":{"cellUnitMetres":{"numerator":1,)"
                         R"("denominator":1},"heightUnitMetres":{"numerator":1,"denominator":100},)"
                         R"("rowDirection":"NegativeZ","datum":"WorldY0"},"rects":[{)" +
                         edge("minX", room.min_x) + "," + edge("minZ", room.min_z) + "," + edge("maxX", room.max_x) +
                         "," + edge("maxZ", room.max_z) + R"(}],"rings":[]},"lowerY":0,"upperY":3})");
    }
    std::string patches;
    for (const auto& [slot, rows] : records) {
        std::vector<std::string> texts;
        for (const auto& [id, text] : rows)
            texts.push_back(text);
        patches.append(patches.empty() ? "" : ",")
            .append(patch_text(patch_key("ground", slot.first, slot.second), {0, 64}, texts));
    }
    auto map = with_rows(bare_river(), {"surfaces", floor_text({.id = "ground"})});
    map = with_rows(std::move(map), {"surfacePatches", patches});
    return with_floor_digests(
        changed(std::move(map), {R"("supportRecipe":)",
                                 R"("buildingIntent":{"payloadVersion":1,"roofLinks":[],"roofGroups":[],"lights":[],)"
                                 R"("markers":[],"storeys":[{"payloadVersion":1,"id":"one","name":"Ground floor",)"
                                 R"("instanceId":null}]},"supportRecipe":)"}));
}

convert_answer converted(const std::string& text) {
    const auto opened = open_map::from_memory(text);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    folder_budget budget;
    return convert_folder(*std::get<std::unique_ptr<open_map>>(opened), models_of("river"), budget);
}

/// A map that is worked out as a whole.
class whole_town {
  public:
    explicit whole_town(const std::string& text) {
        const auto opened = open_map::from_memory(text);
        REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
        constexpr auto most = std::numeric_limits<std::int64_t>::max();
        constexpr auto many = std::numeric_limits<std::int32_t>::max();
        complete_map_expansion_options options;
        options.prefab_limits.maximum = {most, most, most, most, most, most, most, most, most, most};
        options.query_limits = {
            many, many, many, many, many, many, space_refinement_limits{many, many, many, many, many, many}};
        auto answer =
            expand_map_document(std::get<std::unique_ptr<open_map>>(opened)->lease(), models_of("river"), options);
        REQUIRE(std::holds_alternative<complete_map_expansion>(answer));
        whole_ = std::get<complete_map_expansion>(std::move(answer));
    }
    [[nodiscard]] effective_source_input source() const { return whole_.product->context().source(); }

  private:
    complete_map_expansion whole_{};
};

/// Two rooms with a common wall in the middle of every square of the first row to the south.
std::vector<made_room> houses(std::int32_t width) {
    std::vector<made_room> rooms;
    for (std::int32_t x = 0; x < width; ++x) {
        const auto name = "house-" + std::to_string(x);
        const auto west = square_metres * x + 20;
        rooms.push_back({name + "-east", west + 4, 20, west + 8, 26, "outside", x});
        rooms.push_back({name + "-west", west, 20, west + 4, 26, "outside", x});
    }
    return rooms;
}

} // namespace

TEST_SUITE_BEGIN("map_folder_check_rooms");

TEST_CASE("a converted map says how many of its rooms lie inside of their parents") {
    auto rooms = houses(2);
    rooms.push_back({"cupboard", 21, 21, 22, 22, "house-0-west"});
    const auto answer = converted(town(2, 1, rooms));
    REQUIRE(std::holds_alternative<converted_folder>(answer));
    const auto& checked = filled(std::get<converted_folder>(answer).checked);
    CHECK(checked.right_rooms == 5);
    CHECK(checked.unchecked_rooms == 0);
}

TEST_CASE("a map with a room in a wrong place is no source and names the room") {
    struct wrong_case {
        std::string_view what;
        made_room room;
        std::string_view name;
        std::string_view other;
        refusal_reason reason;
    };
    const std::array cases{
        wrong_case{"beyond all ground",
                   {"shed", 500, 20, 504, 24},
                   "shed-outline",
                   "outside",
                   refusal_reason::space_prism_outside_parent},
        wrong_case{"half over the border of the ground",
                   {"shed", 62, 20, 66, 24},
                   "shed-outline",
                   "outside",
                   refusal_reason::space_prism_outside_parent},
        wrong_case{"beside the room around it",
                   {"shed", 40, 40, 42, 42, "house-0-west"},
                   "shed-outline",
                   "house-0-west",
                   refusal_reason::space_prism_outside_parent},
        wrong_case{"in the place of another room",
                   {"shed", 21, 21, 23, 23},
                   "house-0-west",
                   "shed",
                   refusal_reason::space_occupied_overlap},
    };
    for (const auto& row : cases) {
        CAPTURE(row.what);
        auto rooms = houses(1);
        rooms.push_back(row.room);
        const auto answer = converted(town(1, 1, rooms));
        REQUIRE(std::holds_alternative<convert_failure>(answer));
        const auto& failure = std::get<convert_failure>(answer);
        CHECK(failure.fault == convert_fault::unreadable_source);
        CHECK(failure.reason == row.reason);
        CHECK(failure.name() == row.name);
        REQUIRE(failure.target.has_value());
        CHECK(filled(failure.target).name.view() == row.other);
    }
}

TEST_CASE("a map with rooms whose check reaches a limit is not called checked") {
    // The check takes at most 256 rooms at once. These touch, so they are one group, and the house is another one.
    constexpr std::int32_t too_many = 257;
    auto rooms = houses(1);
    for (std::int32_t at = 0; at < too_many; ++at)
        rooms.push_back({"cell-" + std::to_string(at), at, 40, at + 1, 42});
    const auto answer = converted(town(5, 1, rooms));
    REQUIRE(std::holds_alternative<converted_with_unchecked_rooms>(answer));
    const auto& folder = std::get<converted_with_unchecked_rooms>(answer).folder;
    CHECK_FALSE(folder.files.empty());
    CHECK(filled(folder.checked).unchecked_rooms == too_many);
    CHECK(filled(folder.checked).right_rooms == 2);
}

TEST_CASE("the check of rooms counts a group that needs more bytes than it may take, and never passes its budget") {
    const whole_town map(town(1, 1, houses(1)));
    folder_budget budget;
    constexpr std::size_t few_bytes = 4096;
    const auto found = check::check_rooms(map.source(), budget, few_bytes);
    CHECK(found.right == 0);
    CHECK(found.not_checked == 2);
    CHECK(found.wrong == nullptr);
    CHECK(budget.used() == 0);

    folder_budget small(std::uint64_t{32} * 1024);
    CHECK_THROWS_AS(static_cast<void>(check::check_rooms(map.source(), small)), budget_exceeded);
    CHECK(small.used() == 0);
}

TEST_CASE("the check of rooms grows with the rooms and not with their square") {
    std::vector<std::uint64_t> steps;
    for (const std::int32_t width : {4, 16, 64}) {
        const whole_town map(town(width, 1, houses(width)));
        folder_budget budget;
        const auto found = check::check_rooms(map.source(), budget);
        CHECK(found.right == 2 * static_cast<std::uint64_t>(width));
        CHECK(found.not_checked == 0);
        MESSAGE(found.right << " rooms, " << found.steps << " steps");
        steps.push_back(found.steps);
    }
    for (std::size_t at = 1; at < steps.size(); ++at)
        CHECK(steps[at] < 5 * steps[at - 1]);
}

TEST_SUITE_END();
