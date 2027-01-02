#include "map_folder_checks.hpp"
#include "map_painted_ground.hpp"
#include "map_random_rows.hpp"

#include "worlddata/map/folder_check.hpp"
#include "worlddata/map/folder_check_paint.hpp"
#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/folder_ground_weight.hpp"
#include "worlddata/map/folder_paint_homes.hpp"
#include "worlddata/map/folder_refusal.hpp"
#include "worlddata/map/open_map.hpp"
#include "worlddata/map/patch_limits.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <map>
#include <memory>
#include <memory_resource>
#include <optional>
#include <ostream>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;
using maybe_square = std::optional<square_place>;

effective_transform standing_at(double x, double z, double yaw = 0) { return {x, 0, z, yaw, 1}; }

std::unique_ptr<open_map> opened_map(const std::string& text) {
    auto opened = open_map::from_memory(with_floor_digests(text));
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    return std::get<std::unique_ptr<open_map>>(std::move(opened));
}

/// A map without its check, so that the whole of it does not have to resolve.
std::vector<written_file> files_of(const open_map& map, const std::shared_ptr<const verified_assets>& models) {
    folder_budget budget;
    auto answer = convert_folder(map, models, budget, convert_work::write_only);
    if (const auto* failure = std::get_if<convert_failure>(&answer))
        FAIL("fault " << static_cast<int>(failure->fault) << " at " << std::string(failure->name()) << ": "
                      << (failure->writer ? describe(*failure->writer) : std::string()));
    return std::get<converted_folder>(std::move(answer)).files;
}

convert_failure refusal_of(const open_map& map, const std::shared_ptr<const verified_assets>& models) {
    folder_budget budget;
    const auto answer = convert_folder(map, models, budget, convert_work::write_only);
    REQUIRE(std::holds_alternative<convert_failure>(answer));
    return std::get<convert_failure>(answer);
}

bool passes_the_check(const open_map& map, std::span<const written_file> files,
                      const std::shared_ptr<const verified_assets>& models) {
    folder_budget budget;
    const auto answer = check_folder_links(map, files, models, budget);
    if (const auto* failure = std::get_if<check_failure>(&answer))
        FAIL_CHECK(std::string(failure->kind.view()) << " " << std::string(failure->name.view()));
    return std::holds_alternative<check_report>(answer);
}

/// Where the row of each floor stands, and where its patches do by their slots.
struct floor_homes {
    std::map<std::string, maybe_square, std::less<>> rows;
    std::map<std::string, std::map<std::pair<std::int64_t, std::int64_t>, square_place>, std::less<>> patches;
};

floor_homes homes_in(std::span<const written_file> files) {
    floor_homes homes;
    for (const auto& line : lines_of(files)) {
        const auto cells = split(line, '\t');
        if (cells.front() == "settings") {
            for (const auto floor : canonical_items(value_of(cells[1], "surfaces")))
                homes.rows.emplace(canonical_decoded(value_of(floor, "id")), std::nullopt);
            continue;
        }
        const square_place square{number(cells[1]), number(cells[2])};
        if (cells.front() == "thing" && cells[3] == "surface")
            homes.rows.emplace(canonical_decoded(value_of(cells[4], "id")), square);
        if (cells.front() != "patch")
            continue;
        const auto key = value_of(cells[3], "key");
        const auto slot = [&](std::string_view member) {
            return std::int64_t{number(canonical_inside(value_of(key, member)))};
        };
        homes.patches[canonical_decoded(value_of(key, "surfaceId"))].emplace(std::pair{slot("slotX"), slot("slotZ")},
                                                                             square);
    }
    return homes;
}

/// Each paint paints the next one, and the last one paints the floor.
std::vector<made_floor> chain_of_paint(std::size_t length, const std::string& floor) {
    const auto name = [](std::size_t at) {
        const auto digits = std::to_string(at);
        return "paint" + std::string(5 - digits.size(), '0') + digits;
    };
    std::vector<made_floor> chain;
    chain.reserve(length);
    for (std::size_t at = 0; at < length; ++at)
        chain.push_back({.id = name(at), .paints = at + 1 < length ? name(at + 1) : floor});
    return chain;
}

std::vector<painted_lead> leads_of(std::span<const made_floor> paint) {
    std::vector<painted_lead> leads;
    leads.reserve(paint.size());
    for (const auto& floor : paint)
        leads.push_back({floor.id, floor.paints});
    return leads;
}

} // namespace

TEST_SUITE_BEGIN("map_folder_paint_homes");

TEST_CASE("paint without a transform stands with all its patches where the floor stands that it paints") {
    struct homes_case {
        std::string_view what;
        std::vector<made_floor> floors;
        std::vector<std::pair<std::string_view, maybe_square>> homes;
    };
    const std::vector<level_patch> near{{}}, far{{.slot_x = 2}, {.slot_x = 5, .slot_z = 1}};
    const made_floor plain{.id = "plain", .patches = near};
    const made_floor moved{.id = "moved", .patches = near, .pose = standing_at(200, 130)};
    const std::vector<homes_case> cases{
        {"a moved floor", {moved, {.id = "wash", .paints = "moved", .patches = far}}, {{"wash", square_place{3, 2}}}},
        {"paint on paint on a moved floor",
         {{.id = "upper", .paints = "wash", .patches = far}, moved, {.id = "wash", .paints = "moved", .patches = far}},
         {{"wash", square_place{3, 2}}, {"upper", square_place{3, 2}}}},
        {"a floor of map.json", {plain, {.id = "wash", .paints = "plain", .patches = far}}, {{"wash", std::nullopt}}},
        {"paint with a span on a floor of map.json, and paint on that",
         {plain,
          {.id = "upper", .paints = "wash", .patches = near},
          {.id = "wash", .paints = "plain", .patches = far, .room_on = "plain"}},
         {{"wash", square_place{2, -1}}, {"upper", square_place{2, -1}}}},
        {"paint with a transform of its own, and paint on that",
         {moved,
          {.id = "upper", .paints = "wash", .patches = far},
          {.id = "wash", .paints = "moved", .patches = near, .pose = standing_at(-70, 10)}},
         {{"wash", square_place{-2, 0}}, {"upper", square_place{-2, 0}}}},
        {"a circle without a span, and paint that leads to it",
         {{.id = "one", .paints = "two", .patches = near},
          {.id = "two", .paints = "one", .patches = far},
          {.id = "upper", .paints = "one", .patches = far}},
         {{"one", std::nullopt}, {"two", std::nullopt}, {"upper", std::nullopt}}},
        {"a circle with two spans stands where the first of them by id says",
         {plain,
          {.id = "one", .paints = "two", .patches = near},
          {.id = "upper", .paints = "one", .patches = near},
          {.id = "two", .paints = "three", .patches = far, .room_on = "plain"},
          {.id = "three", .paints = "one", .patches = {{.slot_x = 7}}, .room_on = "plain"}},
         {{"one", square_place{7, -1}},
          {"two", square_place{7, -1}},
          {"three", square_place{7, -1}},
          {"upper", square_place{7, -1}}}},
        {"a room in paint leads to the slot of its patch",
         {moved, {.id = "shelf", .room_on = "wash"}, {.id = "wash", .paints = "moved", .patches = near}},
         {{"wash", square_place{3, 2}}, {"shelf", square_place{0, -1}}}},
    };
    const auto models = models_of("river");
    for (const auto& [what, floors, expected] : cases) {
        CAPTURE(what);
        const auto map = opened_map(with_floors(bare_river(), floors));
        const auto files = files_of(*map, models);
        const auto homes = homes_in(files);
        for (const auto& [id, home] : expected) {
            CAPTURE(id);
            REQUIRE(homes.rows.contains(id));
            CHECK(homes.rows.find(id)->second == home);
            const auto made = std::ranges::find(floors, id, &made_floor::id);
            const auto patches = homes.patches.find(id);
            REQUIRE((patches == homes.patches.end() ? 0 : patches->second.size()) == made->patches.size());
            for (const auto& patch : made->patches)
                CHECK(patches->second.at({patch.slot_x, patch.slot_z}) ==
                      home.value_or(square_place{patch.slot_x, -1 - patch.slot_z}));
        }
        CHECK(passes_the_check(*map, files, models));
    }
}

TEST_CASE("every floor is asked once, in a chain of ten thousand and in a circle of ten thousand") {
    constexpr std::size_t length = 10'000;
    auto paint = chain_of_paint(length, "floor");
    std::size_t floors = 0, spans = 0;
    const auto homes_with = [&](maybe_square home, std::string_view with_span) {
        floors = spans = 0;
        const paint_neighbours others{[&](const painted_lead&) {
                                          ++floors;
                                          return home;
                                      },
                                      [&](const painted_lead& lead) {
                                          ++spans;
                                          return lead.paint == with_span ? maybe_square(square_place{7, 7})
                                                                         : std::nullopt;
                                      }};
        return paint_homes(leads_of(paint), others, std::pmr::new_delete_resource());
    };
    const auto all_at = [](const std::pmr::vector<maybe_square>& homes, maybe_square home) {
        return homes.size() == length && std::ranges::count(homes, home) == static_cast<std::ptrdiff_t>(length);
    };
    CHECK(all_at(homes_with(square_place{3, 2}, {}), square_place{3, 2}));
    CHECK(floors == 1);
    CHECK(spans == 0);
    CHECK(all_at(homes_with(std::nullopt, {}), std::nullopt));
    CHECK(floors == 1);
    CHECK(spans == length);

    paint.back().paints = paint.front().id;
    CHECK(all_at(homes_with(std::nullopt, {}), std::nullopt));
    CHECK(floors == 0);
    CHECK(all_at(homes_with(std::nullopt, paint[length / 2].id), square_place{7, 7}));
    CHECK(floors == 0);
}

TEST_CASE("a chain of ten thousand paints goes through the converter and its check") {
    const made_floor moved{.id = "moved", .patches = {{}}, .pose = standing_at(200, 130)};
    auto floors = chain_of_paint(10'000, "moved");
    floors.push_back(moved);
    const auto models = models_of("river");
    const auto map = opened_map(with_floors(bare_river(), floors));
    const auto files = files_of(*map, models);
    const auto homes = homes_in(files);
    CHECK(homes.rows.size() == floors.size());
    CHECK(std::ranges::all_of(homes.rows, [](const auto& row) { return row.second == square_place{3, 2}; }));
    CHECK(passes_the_check(*map, files, models));
}

TEST_CASE("the converter and its check give random paint the same squares") {
    map_random::random_bits random(114);
    std::size_t circles_with_span = 0, circles_without = 0, in_settings = 0;
    for (std::size_t round = 0; round < 2'000; ++round) {
        CAPTURE(round);
        const auto count = static_cast<std::size_t>(1 + random.below(7));
        std::vector<made_floor> paint;
        paint.reserve(count);
        for (std::size_t at = 0; at < count; ++at) {
            const auto under = static_cast<std::size_t>(random.below(count + 2));
            const auto target = under < count ? std::string(1, static_cast<char>('a' + under))
                                              : std::string(under == count ? "moved" : "plain");
            paint.push_back({.id = std::string(1, static_cast<char>('a' + at)),
                             .paints = target,
                             .room_on = random.below(3) == 0 ? "plain" : ""});
        }
        const auto floor_home = [](std::string_view floor) {
            return floor == "moved" ? maybe_square(square_place{3, 2}) : std::nullopt;
        };
        const auto span_home = [](std::string_view id) { return square_place{10 + id.front() - 'a', 0}; };
        const auto made = [&](std::string_view id) { return std::ranges::find(paint, id, &made_floor::id); };
        const paint_neighbours others{[&](const painted_lead& lead) { return floor_home(lead.floor); },
                                      [&](const painted_lead& lead) {
                                          return made(lead.paint)->room_on.empty()
                                                     ? std::nullopt
                                                     : maybe_square(span_home(lead.paint));
                                      }};
        const auto homes = paint_homes(leads_of(paint), others, std::pmr::new_delete_resource());

        // The rows of a map stand in any order.
        auto shuffled = paint;
        random.shuffle(shuffled);
        std::vector<linked_paint> rows;
        rows.reserve(shuffled.size());
        for (const auto& floor : shuffled)
            rows.push_back(
                {{check_kind::surface, floor.id}, {check_kind::surface, floor.paints}, !floor.room_on.empty()});
        const check::painted_ground ground{[&](link_name floor) { return floor_home(floor.id); },
                                           [&](link_name floor) { return span_home(floor.id); }};
        const auto checked = check::spread_paint(rows, ground, std::pmr::new_delete_resource());
        REQUIRE(checked.size() == homes.size());
        for (std::size_t at = 0; at < shuffled.size(); ++at) {
            const auto place = static_cast<std::size_t>(made(shuffled[at].id) - paint.begin());
            CAPTURE(shuffled[at].id);
            CHECK(checked[at] == homes[place]);
        }
        for (std::size_t at = 0; at < count; ++at) {
            auto floor = made(paint[at].paints);
            for (std::size_t steps = 0; floor != paint.end() && floor->id != paint[at].id && steps < count; ++steps)
                floor = made(floor->paints);
            if (floor != paint.end() && floor->id == paint[at].id)
                ++(homes[at] ? circles_with_span : circles_without);
            in_settings += homes[at] ? 0U : 1U;
        }
    }
    CHECK(circles_with_span > 100);
    CHECK(circles_without > 100);
    CHECK(in_settings > circles_without);
}

TEST_CASE("paint on a floor that a building brings stands with the building") {
    const auto map = opened_map(with_floors(
        changed(canonical_line(read_bytes("fixtures/map/maps/yard/whole.json")),
                {R"("position":{"x":24.25,"y":0.25,"z":-3.125})", R"("position":{"x":-150,"y":0.25,"z":90})"}),
        std::array{made_floor{.id = "wash", .paints = "tower/floor", .patches = {{}, {.slot_x = 1}}}}));
    const auto models = models_of("yard");
    const auto files = files_of(*map, models);
    const auto homes = homes_in(files);
    CHECK(homes.rows.at("wash") == square_place{-3, 1});
    for (const auto& [slot, square] : homes.patches.at("wash"))
        CHECK(square == square_place{-3, 1});
    CHECK(homes.patches.at("wash").size() == 2);
    CHECK(passes_the_check(*map, files, models));
}

TEST_CASE("a name that nobody living has gives no square on the way") {
    const auto river = models_of("river"), yard = models_of("yard");
    const auto missing = [](const convert_failure& failure, std::string_view paint, std::string_view floor) {
        CHECK(failure.fault == convert_fault::missing_target);
        CHECK(failure.name() == paint);
        const auto target = failure.target.value_or(check_target{});
        CHECK(target.kind.view() == "surface");
        CHECK(target.name.view() == floor);
        CHECK_FALSE(failure.square.has_value());
    };
    const std::array in_the_middle{made_floor{.id = "first", .paints = "middle", .patches = {{}}},
                                   made_floor{.id = "middle", .paints = "gone", .patches = {{}}}};
    missing(refusal_of(*opened_map(with_floors(bare_river(), in_the_middle)), river), "middle", "gone");

    const std::array on_a_child{made_floor{.id = "wash", .paints = "a/paint", .patches = {{}}}};
    const auto whole = with_floors(canonical_line(read_bytes("fixtures/map/maps/yard/whole.json")), on_a_child);
    CHECK(homes_in(files_of(*opened_map(whole), yard)).rows.at("wash") == square_place{0, -1});
    // The building has lost the child, and its name is kept.
    auto kept = changed(whole, {R"("worldId":"a/paint","numericId":null,"removed":false)",
                                R"("worldId":"a/paint","numericId":null,"removed":true)"});
    kept =
        changed(std::move(kept), {R"("references":[]}}])",
                                  R"("references":[]}},{"type":"Remove","child":{"kind":"Surface","key":"paint"}}])"});
    missing(refusal_of(*opened_map(kept), yard), "wash", "a/paint");
}

TEST_CASE("whoever makes the pages refuses paint away from its floor, with both names") {
    const auto models = models_of("river");
    const made_floor moved{.id = "moved", .patches = {{}}, .pose = standing_at(200, 130)};
    const made_floor plain{.id = "plain", .patches = {{}}};
    const map_copy folder("river");
    const auto pages_with = [&](const std::vector<std::string>& lines) {
        const std::vector<std::string_view> rows(lines.begin(), lines.end());
        write_rows(folder, rows);
        return pages_of(folder.path(""), models);
    };
    const auto settings_in = [](std::vector<std::string>& lines) -> std::string& {
        const auto line = std::ranges::find_if(lines, [](const auto& row) { return row.starts_with("settings\t"); });
        REQUIRE(line != lines.end());
        return *line;
    };
    /// Takes the paint and its patches out of one square and puts them into another one.
    const auto moved_paint = [](std::vector<std::string> lines, std::string_view from, std::string_view to) {
        std::size_t changed_rows = 0;
        for (auto& line : lines)
            if (line.find(R"("id":"wash")") != std::string::npos ||
                line.find(R"("surfaceId":"wash")") != std::string::npos) {
                line = changed(std::move(line), {from, to});
                ++changed_rows;
            }
        REQUIRE(changed_rows == 2);
        return lines;
    };
    const auto refuses = [&](const std::vector<std::string>& lines, const folder_file& file, std::string_view floor) {
        const auto answer = pages_with(lines);
        const auto& failure = refused(answer);
        CHECK(failure.fault == folder_fault::other_owner);
        CHECK(failure.file == file);
        REQUIRE(failure.names);
        CHECK(failure.names->thing == named_thing{"surface", "wash"});
        CHECK(failure.names->target == named_thing{"surface", std::string(floor)});
    };
    const auto lines_with = [&](const made_floor& floor) {
        const std::array floors{floor, made_floor{.id = "wash", .paints = floor.id, .patches = {{.slot_x = 1}}}};
        return lines_of(files_of(*opened_map(with_floors(bare_river(), floors)), models));
    };
    const auto beside_moved = lines_with(moved);
    CHECK(std::holds_alternative<written_files>(pages_with(beside_moved)));
    refuses(moved_paint(beside_moved, "\t3\t2\t", "\t1\t-1\t"), {folder_kind::things, {1, -1}}, "moved");

    // The same paint in map.json, with its patch in the square of its slot.
    auto in_settings = moved_paint(beside_moved, "\t3\t2\t", "\t1\t-1\t");
    std::string row;
    std::erase_if(in_settings, [&](const std::string& line) {
        const bool is_row = line.starts_with("thing\t") && line.find(R"("id":"wash")") != std::string::npos;
        if (is_row)
            row = line.substr(line.find('{'));
        return is_row;
    });
    REQUIRE_FALSE(row.empty());
    auto& settings = settings_in(in_settings);
    settings = with_rows(settings, {"surfaces", row});
    refuses(in_settings, {folder_kind::settings}, "moved");

    // Paint of a floor of map.json has no square to stand in.
    auto in_square = lines_with(plain);
    auto& without_wash = settings_in(in_square);
    const auto floors = std::string(value_of(std::string_view(without_wash).substr(9), "surfaces"));
    const auto items = canonical_items(floors);
    const auto wash = std::ranges::find(items, R"("wash")", [](std::string_view item) { return value_of(item, "id"); });
    REQUIRE(wash != items.end());
    without_wash = changed(without_wash, {"," + std::string(*wash), ""});
    in_square.push_back("thing\t1\t-1\tsurface\t" + std::string(*wash));
    refuses(in_square, {folder_kind::things, {1, -1}}, "plain");
}

TEST_CASE("the check names paint that stands where the old map does not have it") {
    const auto models = models_of("river");
    const auto map_with = [&](std::string_view under) {
        const std::array floors{made_floor{.id = "east", .patches = {{}}, .pose = standing_at(200, 130)},
                                made_floor{.id = "wash", .paints = std::string(under), .patches = {{}}},
                                made_floor{.id = "west", .patches = {{}}, .pose = standing_at(-200, 130)}};
        return opened_map(with_floors(bare_river(), floors));
    };
    const auto east = map_with("east"), west = map_with("west");
    folder_budget budget;
    const auto answer = check_folder_links(*east, files_of(*west, models), models, budget);
    const auto* failure = std::get_if<check_failure>(&answer);
    REQUIRE(failure != nullptr);
    CHECK(failure->kind.view() == "square");
    CHECK(failure->name.view().starts_with("wash "));
    CHECK(failure->square == square_place{-4, 2});
}

TEST_CASE("paint without a transform reaches where its floor stands and has the mark of a turned one") {
    struct reach_case {
        std::string_view what;
        made_floor floor;
        std::optional<effective_transform> pose;
        bool turned;
        std::set<std::pair<std::int32_t, std::int32_t>> squares;
    };
    const auto models = models_of("river");
    const auto floor = [](const effective_transform& pose) {
        return made_floor{.id = "moved", .patches = {{}}, .pose = pose};
    };
    // The patch lies 4 m to the east and to the north of the transform, 2 m beside the border of two squares.
    for (const auto& [what, moved, pose, turned, squares] :
         {reach_case{"no turn", floor(standing_at(210, 130)), std::nullopt, false, {{3, 1}}},
          reach_case{"a turned floor", floor(standing_at(210, 130, 0.5)), std::nullopt, true, {{3, 1}, {3, 2}}},
          reach_case{"only the floor is turned",
                     floor(standing_at(210, 130, 0.5)),
                     standing_at(210, 130),
                     true,
                     {{3, 1}, {3, 2}}},
          reach_case{"only the paint is turned",
                     floor(standing_at(210, 130)),
                     standing_at(210, 130, 0.5),
                     true,
                     {{3, 1}, {3, 2}}}}) {
        CAPTURE(what);
        const std::array floors{moved, made_floor{.id = "wash", .paints = "moved", .patches = {{}}, .pose = pose}};
        const auto map = opened_map(with_floors(bare_river(), floors));
        const auto files = files_of(*map, models);
        std::set<std::pair<std::int32_t, std::int32_t>> found;
        folder_budget budget;
        for (const auto& file : files) {
            if (file.name.kind != folder_kind::reach)
                continue;
            const auto page = read_reach_page(folder_bytes_of(file.text), file.name.place, R"("river")", budget);
            for (const auto& row : page.things)
                if (row.patch && row.id == R"("wash")") {
                    found.emplace(row.square.x, row.square.z);
                    CHECK(row.turned == turned);
                }
        }
        CHECK(found == squares);
        CHECK(passes_the_check(*map, files, models));
    }
}

TEST_CASE("paint with a transform of its own reaches one cell further than a floor") {
    const auto models = models_of("river");
    const auto pose = standing_at(210, 130);
    const std::array floors{made_floor{.id = "moved", .patches = {{}}, .pose = pose},
                            made_floor{.id = "wash", .paints = "moved", .patches = {{}}, .pose = pose}};
    const auto map = opened_map(with_floors(bare_river(), floors));
    const auto files = files_of(*map, models);
    std::map<std::string, std::array<std::int64_t, 4>, std::less<>> boxes;
    folder_budget budget;
    for (const auto& file : files)
        if (file.name.kind == folder_kind::reach)
            for (const auto& row :
                 read_reach_page(folder_bytes_of(file.text), file.name.place, R"("river")", budget).things)
                boxes.emplace(canonical_decoded(row.id), row.box);
    const auto floor = boxes.at("moved"), paint = boxes.at("wash");
    for (std::size_t side = 0; side < floor.size(); ++side) {
        CAPTURE(side);
        CHECK(std::abs(paint.at(side) - floor.at(side)) == 100);
    }
    CHECK(passes_the_check(*map, files, models));
}

TEST_CASE("the rows of a building have the mark when its paint or the floor under it is turned") {
    struct building_case {
        std::string_view house;
        std::string_view under;
        bool turned;
    };
    const auto models = models_of("yard");
    const auto yard = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
    for (const auto& [house, under, turned] :
         {building_case{"0", "0", false}, building_case{"0.371", "0", true}, building_case{"0", "0.371", true}}) {
        CAPTURE(house);
        CAPTURE(under);
        auto text = changed(yard, {R"("position":{"x":2.25,"y":0.25,"z":-3.125},"yawRadians":0.371)",
                                   R"("position":{"x":2.25,"y":0.25,"z":-3.125},"yawRadians":)" + std::string(house)});
        text = with_floors(std::move(text),
                           std::array{made_floor{
                               .id = "moved", .patches = {{}}, .pose = standing_at(8, -4, under == "0" ? 0 : 0.371)}});
        // The paint of the hut lies on the moved floor, which stands with it in the same square.
        const auto hut = canonical_line(read_bytes("fixtures/map/maps/yard/assets/hut"));
        const auto children = canonical_items(value_of(hut, "children"));
        const auto paint = std::ranges::find(children, R"({"kind":"Surface","key":"paint"})",
                                             [](std::string_view child) { return value_of(child, "key"); });
        REQUIRE(paint != children.end());
        text = with_rows(std::move(text),
                         {"overrides", R"({"type":"Replace","child":{"kind":"Surface","key":"paint"},"value":)" +
                                           changed_everywhere(std::string(*paint), {R"("exterior")", R"("moved")"}) +
                                           "}"});
        const auto map = opened_map(text);
        const auto files = files_of(*map, models);
        std::size_t rows = 0;
        folder_budget budget;
        for (const auto& file : files)
            if (file.name.kind == folder_kind::reach)
                for (const auto& row :
                     read_reach_page(folder_bytes_of(file.text), file.name.place, R"("yard")", budget).things)
                    if (row.kind == thing_kind::instance && row.id == R"("a")") {
                        ++rows;
                        CHECK(row.turned == turned);
                    }
        CHECK(rows > 0);
        CHECK(passes_the_check(*map, files, models));
    }
}

TEST_CASE("a ground over its limit says which floor takes the most, with its paint") {
    const auto limit = folder_limit(folder_kind::ground);
    const auto patch = [](std::string_view floor, std::size_t bytes) {
        auto row = R"({"key":{"surfaceId":")" + std::string(floor) + R"(","slotX":"0","slotZ":"0"},"pad":")";
        REQUIRE(bytes > row.size() + 2);
        return row.append(bytes - row.size() - 2, 'x').append("\"}");
    };
    const auto full = patch("moved", max_patch_encoded_bytes), wash = patch("wash", max_patch_encoded_bytes),
               upper = patch("upper", max_patch_encoded_bytes), other = patch("other", max_patch_encoded_bytes);
    std::vector<std::string_view> rows(10, full);
    rows.insert(rows.end(), 4, other);
    rows.insert(rows.end(), 12, upper);
    rows.insert(rows.end(), 5, wash);
    const square_place square{3, 2};
    const auto with_last = [&](const std::string& last) {
        auto all = rows;
        all.push_back(last);
        const std::array floors{floor_text({.id = "moved"}), floor_text({.id = "other"}),
                                floor_text({.id = "upper", .paints = "wash"}),
                                floor_text({.id = "wash", .paints = "moved"})};
        const std::vector<std::string_view> floor_rows(floors.begin(), floors.end());
        folder_budget budget;
        return write_ground(square, R"("river")", all, budget, floor_rows);
    };
    const auto small = with_last(patch("moved", 1'000));
    const auto last = limit - small.size() + 1'000;
    CHECK(with_last(patch("moved", last)).size() == limit);
    try {
        static_cast<void>(with_last(patch("moved", last + 1)));
        FAIL_CHECK("the ground was written");
    } catch (const folder_refused& error) {
        CHECK(error.detail.fault == folder_fault::over_limit);
        CHECK(error.detail.file == folder_file{folder_kind::ground, square});
        CHECK(error.detail.found_bytes == limit + 1);
        const auto most = error.detail.heaviest ? *error.detail.heaviest : heaviest_floor{};
        CHECK(most.name == "moved");
        CHECK(most.floor_bytes == 10 * max_patch_encoded_bytes + last + 1);
        CHECK(most.paint_bytes == 17 * max_patch_encoded_bytes);
    }
}

TEST_SUITE_END();
