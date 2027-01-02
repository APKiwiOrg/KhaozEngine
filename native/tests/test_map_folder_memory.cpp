#include "failing_allocations.hpp"
#include "map_both_formats.hpp"
#include "map_dense_world.hpp"
#include "map_folder_border.hpp"
#include "map_folder_charge_watch.hpp"
#include "map_folder_copy.hpp"
#include "map_folder_rows.hpp"
#include "map_loose_pieces.hpp"
#include "map_made_world.hpp"
#include "map_wide_ground.hpp"

#include "worlddata/map/answer_errors.hpp"
#include "worlddata/map/folder_ground.hpp"
#include "worlddata/map/folder_hash.hpp"
#include "worlddata/map/folder_homes.hpp"
#include "worlddata/map/folder_page_sources.hpp"
#include "worlddata/map/folder_refusal.hpp"
#include "worlddata/map/folder_root.hpp"
#include "worlddata/map/folder_row_form.hpp"
#include "worlddata/map/folder_scene_loads.hpp"
#include "worlddata/map/folder_scene_source.hpp"
#include "worlddata/map/folder_squares.hpp"
#include "worlddata/map/folder_writing.hpp"
#include "worlddata/map/map_folder.hpp"
#include "worlddata/map/prefab_set.hpp"
#include "worlddata/map/refusal_error.hpp"
#include "worlddata/map/root_digest.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_capture_checks.hpp"
#include "worlddata/map/scene_manifest.hpp"
#include "worlddata/map/scoped_scene.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <filesystem>
#include <functional>
#include <iterator>
#include <memory>
#include <new>
#include <optional>
#include <set>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <system_error>
#include <utility>
#include <variant>
#include <vector>

namespace {

namespace counted = khaoz::test;
using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

constexpr std::string_view yard = "fixtures/map/format-10/yard";
/// What nobody charges: the path of a file and the members of a single row, which are at most 64.
constexpr std::ptrdiff_t small_change = 4096;

template <typename Value> const Value& read_page(const folder_answer<std::optional<Value>>& answer) {
    const auto* found = std::get_if<std::optional<Value>>(&answer);
    if (found == nullptr || !found->has_value())
        throw std::runtime_error("the page is not there");
    return **found;
}

/// Squares together with what their loading has said.
struct loaded {
    std::unique_ptr<folder_squares> squares;
    std::optional<folder_failure> failure;
};

template <typename Value> std::optional<folder_fault> fault_of(const folder_answer<Value>& answer) {
    const auto* failure = std::get_if<folder_failure>(&answer);
    return failure == nullptr ? std::nullopt : std::optional(failure->fault);
}

std::optional<folder_fault> fault_of(const loaded& answer) {
    return answer.failure ? std::optional(answer.failure->fault) : std::nullopt;
}

/// What an answer says, for a test that fails.
template <typename Value> std::string words_of(const folder_answer<Value>& answer) {
    const auto* failure = std::get_if<folder_failure>(&answer);
    return failure == nullptr ? "with content" : describe(*failure);
}

std::string words_of(const loaded& answer) { return answer.failure ? describe(*answer.failure) : "with content"; }

loaded load_window(const map_folder& map, const square_window& window, folder_budget& budget) {
    loaded all{std::make_unique<folder_squares>(map, budget), std::nullopt};
    all.failure = all.squares->load(window);
    if (!all.failure)
        all.failure = all.squares->load_plants(window, 0);
    if (all.failure)
        all.squares.reset();
    return all;
}

/// The deck of the yard with so many pieces of floor. Each piece is small, and each becomes a child of its building.
std::string deck_of_patches(int count) {
    const auto deck = read_bytes("fixtures/map/maps/yard/assets/deck-support");
    std::string patches("["), slots("[");
    for (int n = 0; n < count; ++n) {
        const auto number = std::to_string(n);
        patches.append(n == 0 ? "" : ",").append(R"({"key":{"surfaceId":"floor","slotX":")").append(number);
        patches.append(R"(","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,"heights":")");
        patches.append(R"(AAAAAAAAAAAAAAAAAAAAAA==","cells":"AAAAAAAAAAA=","presence":"AQAAAAAAAAA=",)");
        patches.append(R"("cornerDependencies":[],"edgeSubdivisions":[],"records":[]})");
        slots.append(n == 0 ? "" : ",").append(R"({"path":"/patches/)").append(number);
        slots.append(R"(/key/surfaceId","target":{"scope":"Local","kind":"Surface","id":"floor"}})");
    }
    const auto broad = changed(deck, {value_of(deck, "patches"), patches.append("]")});
    return changed(broad, {value_of(deck, "references"), slots.append("]")});
}

/// Checks that a piece of work takes no more at any time than it charges, and keeps what it says.
template <typename Work> void check_charges(const Work& work, std::optional<folder_fault> expected = std::nullopt) {
    folder_budget budget;
    const auto before = counted::live_bytes();
    std::ptrdiff_t uncharged = 0;
    counted::reset_peak_bytes();
    const auto kept = [&] {
        const charge_watch watch(budget);
        auto answer = work(budget);
        uncharged = watch.uncharged();
        return answer;
    }();
    const auto left = counted::live_bytes() - before, peak = counted::peak_bytes() - before;
    INFO(words_of(kept));
    CHECK(fault_of(kept) == expected);
    CHECK(uncharged <= small_change);
    CHECK(peak <= static_cast<std::ptrdiff_t>(budget.peak()) + small_change);
    CHECK(std::abs(left - static_cast<std::ptrdiff_t>(budget.used())) <= small_change);
}

/// Checks that work with one byte too little is refused, and that it then takes and keeps nothing.
template <typename Work> void check_limit(const Work& work) {
    folder_budget free;
    CHECK_FALSE(fault_of(work(free)).has_value());
    folder_budget enough(free.peak());
    CHECK_FALSE(fault_of(work(enough)).has_value());
    CHECK(enough.left() + enough.used() == free.peak());

    const auto before = counted::live_bytes();
    folder_budget little(free.peak() - 1);
    CHECK(fault_of(work(little)) == folder_fault::over_budget);
    CHECK(little.used() == 0);
    CHECK(counted::live_bytes() == before);
    folder_budget nothing(0);
    counted::reset_peak_bytes();
    CHECK(fault_of(work(nothing)) == folder_fault::over_budget);
    CHECK(counted::peak_bytes() - before <= small_change);
}

/// The settings of the yard with many floors, which say everything or nothing but their name.
std::string many_floors(const map_copy& copy, std::size_t count, bool whole) {
    const auto line = canonical_line(copy.read("map.json"));
    const auto floors = value_of(line, "surfaces");
    const std::string first(canonical_items(floors).front());
    const std::string id(value_of(first, "id"));
    std::string many("[");
    for (std::size_t at = 0; at < count; ++at) {
        const auto name = "\"f" + std::to_string(at) + "\"";
        many.append(at == 0 ? "" : ",").append(whole ? changed(first, {id, name}) : R"({"id":)" + name + "}");
    }
    return indented_form(changed(line, {floors, many.append("]")}));
}

/// A list of single digits, which gives the most rows for its bytes.
std::string digits(std::size_t bytes) {
    std::string list("[0");
    while (list.size() + 1 < bytes)
        list.append(",0");
    return list.append("]");
}

/// The rows of MapFolderRows in the place of a whole map, with the pages that belong to them.
void write_with_pages(const map_copy& map, std::span<const std::string_view> rows) {
    write_rows(map, rows);
    folder_budget budget;
    const loose_pieces pieces(map.path(""));
    const auto pages = write_pages(pieces.pieces(), models_of("river"), budget);
    REQUIRE(std::holds_alternative<std::vector<written_file>>(pages));
    for (const auto& page : std::get<std::vector<written_file>>(pages))
        map.write({folder_path(page.name).value_or(""), page.text});
}

const foliage::layer& filled_layer(folder_scene_loads& loads, std::string_view id) {
    const auto* layer = loads.chunks().layer(id);
    REQUIRE(layer != nullptr);
    return *layer;
}

/// Checks that the questions charge before they take, and that one byte less than they need ends them.
template <typename Ask>
void check_plant_charges(const std::string& folder, const std::shared_ptr<const verified_assets>& models,
                         const Ask& ask) {
    const auto before = counted::live_bytes();
    {
        folder_scene_loads loads(folder, models, 1ULL << 40U);
        const charge_watch watch(loads.budget());
        ask(loads);
        CHECK(watch.uncharged() <= small_change);
    }
    std::uint64_t most = 0;
    {
        folder_scene_loads loads(folder, models, 1ULL << 40U);
        ask(loads);
        most = loads.budget().peak();
    }
    CHECK(counted::live_bytes() == before);
    for (const std::uint64_t less : {std::uint64_t{0}, std::uint64_t{1}}) {
        std::optional<scene_status> refused;
        try {
            folder_scene_loads loads(folder, models, most - less);
            ask(loads);
        } catch (const scene_refused& ended) {
            refused = ended.status;
        }
        CHECK(refused == (less == 0 ? std::nullopt : std::optional(scene_status::capacity_exceeded)));
    }
}

} // namespace

TEST_SUITE_BEGIN("map_folder_memory");

TEST_CASE("a map and its pages charge what they take") {
    check_charges([](folder_budget& budget) { return map_folder::open(yard, budget); });
    {
        // No page tells how long a start page is, and this one is more than small change.
        const made_world world({12, 1});
        const auto place = world.place();
        check_charges([&](folder_budget& budget) { return map_folder::open(place, budget); });
    }
    folder_budget first;
    const auto opened = map_folder::open(yard, first);
    REQUIRE(std::holds_alternative<map_folder>(opened));
    const auto& map = std::get<map_folder>(opened);
    check_charges([&](folder_budget& budget) { return map.region({0, -1}, budget); });
    check_charges([&](folder_budget& budget) { return map.reach({0, 0}, budget); });
    check_charges([&](folder_budget& budget) { return map.models(budget); });
    check_charges([&](folder_budget& budget) { return map.places({0, -1}, budget); });
    check_charges([&](folder_budget& budget) { return map.ids(0, budget); });
    check_charges([&](folder_budget& budget) { return map.numbers_with(1, budget); });
    const auto models = models_of("yard");
    auto again = map_folder::open(yard, first);
    REQUIRE(std::holds_alternative<map_folder>(again));
    const auto compare = [&](folder_budget& budget) -> folder_answer<bool> {
        if (auto failure = std::get<map_folder>(again).check_models(*models, budget))
            return *std::move(failure);
        return true;
    };
    check_charges(compare);
    check_limit(compare);

    // What a page keeps is counted to the byte.
    for (const bool reach : {false, true}) {
        folder_budget budget;
        const auto before = counted::live_bytes();
        const auto region_answer = reach ? folder_answer<std::optional<region_page>>() : map.region({0, -1}, budget);
        const auto reach_answer = reach ? map.reach({0, 0}, budget) : folder_answer<std::optional<reach_page>>();
        const auto kept = counted::live_bytes() - before;
        CHECK(kept == static_cast<std::ptrdiff_t>(budget.used()));
        CHECK(budget.used() ==
              (reach ? read_page(reach_answer).retained_bytes() : read_page(region_answer).retained_bytes()));
    }
}

TEST_CASE("settings that are mostly rows charge their rows") {
    const map_copy copy("yard");
    copy.save("map.json", many_floors(copy, 3'000, true));
    const auto place = copy.place();
    check_charges([&](folder_budget& budget) { return map_folder::open(place, budget); });
    check_limit([&](folder_budget& budget) { return map_folder::open(place, budget); });
    copy.save("map.json", many_floors(copy, 60'000, false));
    check_charges([&](folder_budget& budget) { return map_folder::open(place, budget); }, folder_fault::malformed);

    // Models of a single digit give the most of them for the bytes of the file.
    const map_copy models("yard");
    const auto line = canonical_line(models.read("map.json"));
    models.save("map.json", indented_form(changed(line, {value_of(line, "nativeAssets"), digits(400'000)})));
    const auto other = models.place();
    check_charges([&](folder_budget& budget) { return map_folder::open(other, budget); }, folder_fault::malformed);

    // One name of two million letters.
    for (const std::string_view name : {R"("id":"moss")", R"("key":"bath/water")", R"("path":"assets/manifest")"}) {
        CAPTURE(name);
        const map_copy one("yard");
        const auto text = canonical_line(one.read("map.json"));
        const auto longer = std::string(name.substr(0, name.size() - 1)).append(2'000'000, 'x').append("\"");
        one.save("map.json", indented_form(changed(text, {name, longer})));
        const auto third = one.place();
        check_charges([&](folder_budget& budget) { return map_folder::open(third, budget); });
        // At every moment, because the largest charge comes late.
        for (std::uint64_t limit = 2'000'000; limit < 64'000'000; limit += limit / 4) {
            CAPTURE(limit);
            folder_budget little(limit);
            const auto before = counted::live_bytes();
            counted::reset_peak_bytes();
            CHECK(fault_of(map_folder::open(third, little)) == folder_fault::over_budget);
            CHECK(counted::peak_bytes() - before <= static_cast<std::ptrdiff_t>(limit) + small_change);
        }
    }
}

TEST_CASE("a row of another form takes no more than it charges") {
    const map_files yard_files("yard"), shore_files("shore");
    struct long_row {
        const map_files& files;
        thing_list list;
        std::string_view name;
    };
    const auto check = [](std::string_view row, std::string_view value, const auto& first_wrong) {
        CAPTURE(value);
        for (const std::size_t bytes : {std::size_t{1}, std::size_t{40'000}, std::size_t{55'000}}) {
            const auto text = changed(std::string(row), {value, digits(bytes)});
            folder_budget budget;
            const auto before = counted::live_bytes();
            counted::reset_peak_bytes();
            CHECK(first_wrong(text, budget));
            CHECK(counted::peak_bytes() - before <= static_cast<std::ptrdiff_t>(budget.peak()));
            // A block stays only as its text while it is compared.
            CHECK(budget.peak() <= row_form::typed_bytes(text.size() + 1'024) + 2 * text.size() + 1'024);
            CHECK(budget.used() == 0);
        }
    };
    for (const auto& [files, list, member] : {long_row{yard_files, thing_list::marker, "tags"},
                                              {yard_files, thing_list::instance, "overrides"},
                                              {yard_files, thing_list::area, "tags"},
                                              {yard_files, thing_list::placement, "tags"},
                                              {shore_files, thing_list::water, "covers"}}) {
        const row_form form{canonical_object(files.settings_line)};
        for (const auto& [at, square] : files.squares)
            if (const auto& rows = square.of(list); !rows.empty())
                check(rows.front(), value_of(rows.front(), member), [&](std::string_view text, folder_budget& budget) {
                    return form.first_wrong(list, std::span(&text, 1), budget) == 0;
                });
    }
    // A record of a patch holds the list that takes the most.
    const auto& patches = yard_files.squares.at({0, -4}).patches;
    REQUIRE_FALSE(patches.empty());
    const auto records = canonical_items(value_of(patches.front(), "records"));
    check(patches.front(), value_of(records.front(), "walls"),
          [](std::string_view text, folder_budget& budget) { return !row_form::patch(text, budget); });
}

TEST_CASE("the squares of a window charge what they take") {
    folder_budget first;
    const auto opened = map_folder::open(yard, first);
    REQUIRE(std::holds_alternative<map_folder>(opened));
    const auto& map = std::get<map_folder>(opened);
    for (const auto& window : {square_window{{-1, -1}, {0, 0}}, {{0, -4}, {0, -4}}}) {
        check_charges([&](folder_budget& budget) { return load_window(map, window, budget); });
        check_limit([&](folder_budget& budget) { return load_window(map, window, budget); });
    }

    const made_world world({2, 64});
    const auto place = world.place();
    const auto many = map_folder::open(place, first);
    REQUIRE(std::holds_alternative<map_folder>(many));
    check_charges(
        [&](folder_budget& budget) { return load_window(std::get<map_folder>(many), {{0, 0}, {15, 15}}, budget); });
}

/// Asks a map folder everything that a window of ground asks. Gives the most that it took and did not charge, without
/// the answer that the caller keeps for the next question.
std::ptrdiff_t ask_for_ground(folder_scene_loads& loads, const scene_box& box, std::string_view floor) {
    const charge_watch watch(loads.budget());
    loads.prepare_once(box);
    const auto found =
        loads.settled([&](folder_scene_rows& rows) { return rows.touching(box, scene_channels::terrain); });
    REQUIRE_FALSE(found.empty());
    const auto near = loads.settled([&](folder_scene_rows& rows) { return rows.around(found); });
    REQUIRE(near.size() >= found.size());
    static_cast<void>(loads.settled([&](folder_scene_rows& rows) { return rows.surface(floor); }));
    static_cast<void>(loads.settled([&](folder_scene_rows& rows) { return rows.record("nobody"); }));
    return watch.uncharged() - static_cast<std::ptrdiff_t>(found.capacity() * sizeof(const folder_patch*));
}

TEST_CASE("the ground of a window charges what it takes") {
    const map_trace::scratch_folder made;
    // Enough squares that a list of them is more than small change.
    const dense_world world(made.path, {12, 12, 0});
    const auto many = made.path.u8string();
    struct window {
        std::string folder;
        std::string_view models;
        scene_box box;
        std::string_view floor;
    };
    for (const auto& asked : {window{"fixtures/map/format-10/river", "river", {-8, -64, -8, 16, 64, 12}, "floor"},
                              {{many.begin(), many.end()}, "yard", {1, -64, 1, 767, 64, 767}, "floor_1"}}) {
        CAPTURE(asked.folder);
        const auto models = models_of(asked.models);
        const auto before = counted::live_bytes();
        std::uint64_t most = 0;
        {
            folder_scene_loads loads(asked.folder, models, 1ULL << 40U);
            const auto opened = counted::live_bytes() - before;
            CHECK(opened <= static_cast<std::ptrdiff_t>(loads.held_bytes()) + small_change);
            const auto uncharged = ask_for_ground(loads, asked.box, asked.floor);
            CHECK(uncharged <= small_change);
            most = loads.budget().peak();
        }
        CHECK(counted::live_bytes() == before);
        const auto asking_with = [&](std::uint64_t limit) {
            folder_scene_loads loads(asked.folder, models, limit);
            static_cast<void>(ask_for_ground(loads, asked.box, asked.floor));
        };
        CHECK_NOTHROW(asking_with(most));
        std::optional<scene_status> refused;
        try {
            asking_with(most - 1);
        } catch (const scene_refused& ended) {
            refused = ended.status;
        }
        CHECK((refused == scene_status::capacity_exceeded));
        CHECK(counted::live_bytes() == before);
    }
}

TEST_CASE("the tables that say what touches a patch charge what they take") {
    const map_copy copy("river");
    // So many lines that their tables are more than small change.
    const std::string key = R"({"surfaceId":"floor","slotX":"0","slotZ":"0"})";
    // They cross the corner in which all four patches meet, so each of them is in three lists.
    const auto point = [](std::int32_t x) {
        return R"({"vertex":{"surfaceId":"floor","address":{"x":")" + std::to_string(x) +
               R"(","z":"0","d":1}},"heightUnits":null})";
    };
    std::string lines("\"records\":[");
    for (std::int32_t n = 1000; n < 3000; ++n)
        lines.append(R"({"type":"chain","id":"a)" + std::to_string(n) + R"(","kind":0,"sourcePatch":)" + key +
                     ",\"vertices\":[" + point(0) + "," + point(1) + "]},");
    copy.edit("pieces/s_0_-1.ground.jsonl", {"\"records\":[", lines});
    const auto loads = std::make_shared<folder_scene_loads>(copy.place(), models_of("river"), 1ULL << 40U);
    const folder_ground ground(loads);
    constexpr std::array roles{surface_role::support_floor};
    const space_scope scope{{0, 0}, {-8, -8}, {16, 12}, {}, {}, roles, {}, {}};
    const std::array floors{ground.surface("floor")};
    auto opened = ground.open(scope, {.floors = floors});
    REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(opened));
    auto& session = *std::get<std::unique_ptr<acquisition_source>>(opened);
    const auto found = session.find();
    REQUIRE(std::holds_alternative<acquisition_discovery>(found.value));
    const auto& patches = std::get<acquisition_discovery>(found.value).found.patches;
    REQUIRE(patches.size() == 4);
    {
        const charge_watch watch(loads->budget());
        const auto records = session.incidents(patches.front().key.view());
        CHECK(std::holds_alternative<std::optional<std::span<const surface_incident_record>>>(records));
        CHECK(watch.uncharged() <= small_change);
    }
    {
        // A slot without ground keeps its name too, so that nobody reads it again.
        const charge_watch watch(loads->budget());
        for (std::int64_t slot = 100; slot < 300; ++slot)
            CHECK(std::holds_alternative<patch_answer>(session.read({"floor", slot, 0}).value));
        CHECK(watch.uncharged() <= small_change);
    }
    {
        // Many floors over each other. No row leads to another square, so nothing else pays for the lists.
        const map_copy tower("river");
        const auto settings = canonical_line(tower.read("map.json"));
        const std::string level(canonical_items(value_of(settings, "surfaces")).front());
        std::string levels("[");
        std::vector<std::string> ground_rows;
        ground_rows.reserve(40);
        for (int at = 10; at < 50; ++at) {
            const auto name = "floor-" + std::to_string(at);
            levels.append(levels.size() == 1 ? "" : ",");
            levels.append(changed(level, {R"("id":"floor")", R"("id":")" + name + "\""}));
            const auto place = patch_key(name, 0, -1);
            std::vector<std::string> walls;
            walls.reserve(300);
            if (at == 10)
                for (int line = 1000; line < 1300; ++line)
                    walls.push_back(chain("line-" + std::to_string(line), place, {{20, -32}, {21, -32}}));
            ground_rows.push_back("patch\t0\t0\t" + patch_text(place, {28, 8}, walls));
        }
        const auto settings_row = "settings\t" + changed(settings, {value_of(settings, "surfaces"), levels + "]"});
        std::vector<std::string_view> tower_rows{settings_row};
        tower_rows.insert(tower_rows.end(), ground_rows.begin(), ground_rows.end());
        write_with_pages(tower, tower_rows);

        const auto levels_loads = std::make_shared<folder_scene_loads>(tower.place(), models_of("river"), 1ULL << 40U);
        const folder_ground tower_ground(levels_loads);
        const space_scope over_lines{{0, 0}, {10, 30}, {30, 34}, {}, {}, roles, {}, {}};
        const std::array second{tower_ground.surface("floor-11")};
        auto above = tower_ground.open(over_lines, {.floors = second});
        REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(above));
        auto& above_session = *std::get<std::unique_ptr<acquisition_source>>(above);
        REQUIRE(std::holds_alternative<acquisition_discovery>(above_session.find().value));
        const charge_watch watch(levels_loads->budget());
        const auto records = above_session.incidents({"floor-11", 0, -1});
        const auto* lines_there = std::get_if<std::optional<std::span<const surface_incident_record>>>(&records);
        REQUIRE(lines_there != nullptr);
        CHECK(lines_there->value_or(std::span<const surface_incident_record>{}).size() == 300);
        CHECK(watch.uncharged() <= small_change);
    }
    {
        // Each line of the patch in the east has a row in the other square. Everything is read before, so that no file
        // pays for the list of squares.
        const map_copy pair("river");
        const auto east = patch_key("floor", 1, -1);
        std::vector<std::string> walls;
        walls.reserve(2000);
        for (int line = 1000; line < 3000; ++line)
            walls.push_back(chain("line-" + std::to_string(line), east, {{64, -32}, {65, -32}}));
        const auto settings_row = "settings\t" + canonical_line(pair.read("map.json"));
        const auto west_row = "patch\t0\t0\t" + patch_text(patch_key("floor", 0, -1), {28, 8}, {}),
                   east_row = "patch\t1\t0\t" + patch_text(east, {28, 8}, walls);
        write_with_pages(pair, std::array<std::string_view, 3>{settings_row, west_row, east_row});
        folder_scene_loads pair_loads(pair.place(), models_of("river"), 1ULL << 40U);
        bool read = false;
        const auto* west = pair_loads.settled([&](folder_scene_rows& rows) -> row_answer<const square_ground*> {
            if (!std::exchange(read, true))
                return not_loaded{.squares = {{0, 0}, {1, 0}}, .reach = {{0, 0}}};
            return rows.ground({0, 0});
        });
        REQUIRE(west != nullptr);
        const std::array<const folder_patch*, 1> asked{west->patches.front().get()};
        const charge_watch watch(pair_loads.budget());
        CHECK(pair_loads.settled([&](folder_scene_rows& rows) { return rows.around(asked); }).size() == 2);
        CHECK(watch.uncharged() <= small_change);
    }
    {
        // A floor of small cells has more patches in one square than small change holds. Everything is read before.
        const map_copy fine("river");
        std::vector<std::string> rows{
            "settings\t" + changed(canonical_line(fine.read("map.json")),
                                   {R"("id":"floor","frame":{"cellUnitMetres":{"numerator":1,"denominator":1})",
                                    R"("id":"floor","frame":{"cellUnitMetres":{"numerator":1,"denominator":64})"})};
        constexpr std::int32_t columns = 40, lines_of_patches = 33;
        for (std::int32_t z = -lines_of_patches; z < 0; ++z)
            for (std::int32_t x = 0; x < columns; ++x)
                rows.push_back("patch\t0\t0\t" + patch_text(patch_key("floor", x, z), {28, 1}, {}));
        write_with_pages(fine, std::vector<std::string_view>(rows.begin(), rows.end()));
        folder_scene_loads fine_loads(fine.place(), models_of("river"), 1ULL << 40U);
        bool read = false;
        REQUIRE(fine_loads.settled([&](folder_scene_rows& rows_read) -> row_answer<const square_ground*> {
            if (!std::exchange(read, true))
                return not_loaded{.squares = {{0, 0}}, .reach = {{0, 0}}};
            return rows_read.ground({0, 0});
        }) != nullptr);
        const std::array<surface_slot_rect, 1> slots{{{0, -lines_of_patches, columns, 0}}};
        const charge_watch watch(fine_loads.budget());
        CHECK(fine_loads.settled([&](folder_scene_rows& all) { return all.patches_in("floor", slots); }).size() ==
              columns * lines_of_patches);
        CHECK(watch.uncharged() <= small_change);
    }
    {
        // The patches of a window that asks for a room are looked up together. Everything is read before.
        const map_trace::scratch_folder place;
        const dense_world world(place.path, {12, 12, 0});
        const auto folder = place.path.u8string();
        const auto many = std::make_shared<folder_scene_loads>(std::string(folder.begin(), folder.end()),
                                                               models_of("yard"), 1ULL << 40U);
        const folder_ground wide(many);
        std::vector<const map_surface*> all_floors;
        for (const auto& floor : many->rows().settings_floors())
            all_floors.push_back(&floor);
        const std::array<std::string_view, 1> nobody{"nobody"};
        space_scope whole{{0, 0}, {1, 1}, {767, 767}, {}, {}, roles, {}, {}};
        whole.limits.candidate_patches = 1000;
        for (const bool by_room : {false, true}) {
            if (by_room)
                whole.space_ids = nobody;
            auto answer = wide.open(whole, {.floors = all_floors});
            REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(answer));
            const charge_watch watch(many->budget());
            const auto inside = std::get<std::unique_ptr<acquisition_source>>(answer)->find();
            REQUIRE(std::holds_alternative<acquisition_discovery>(inside.value));
            CHECK(std::get<acquisition_discovery>(inside.value).found.patches.empty() == by_room);
            if (by_room)
                CHECK(watch.uncharged() <= small_change);
        }
    }
    // A session that has read everything and finds no room for its own rows does not blame the system.
    auto next = ground.open(scope, {.floors = floors});
    REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(next));
    REQUIRE(loads->budget().charge(loads->budget().left()));
    const auto answer = std::get<std::unique_ptr<acquisition_source>>(next)->find();
    const auto* full = std::get_if<refusal>(&answer.value);
    REQUIRE(full != nullptr);
    CHECK(full->budget().view() == "MaxFolderBytes");
}

/// Puts ground into the square 1 alone, which stores records that lie 136 m further east, over no ground.
void store_over_nothing(const map_copy& made, const std::vector<std::string>& records) {
    const auto settings = "settings\t" + canonical_line(made.read("map.json"));
    const auto ground = "patch\t1\t0\t" + patch_text(patch_key("floor", 1, -1), {28, 8}, records);
    write_with_pages(made, std::array<std::string_view, 2>{settings, ground});
}

TEST_CASE("the records that lie over a window without ground charge what they take") {
    // The lines lie in another square than their patch, or beside its ground in the same one.
    std::int32_t metres = 200, south = 32;
    SUBCASE("a row names them in the square under the window") {}
    SUBCASE("the square under the window stores them") {
        metres = 100;
        south = 10;
    }
    CAPTURE(metres);
    const auto square = metres / square_metres;
    // So many lines that their lists are more than small change.
    constexpr int last = 3000, first_line = 1000;
    std::vector<std::string> lines;
    lines.reserve(last - first_line);
    for (int line = first_line; line < last; ++line)
        lines.push_back(
            chain("line-" + std::to_string(line), patch_key("floor", 1, -1), {{metres, -south}, {metres + 1, -south}}));
    const map_copy copy("river");
    store_over_nothing(copy, lines);
    const auto loads = std::make_shared<folder_scene_loads>(copy.place(), models_of("river"), 1ULL << 40U);
    const folder_ground ground(loads);
    // The ground and the rows are read before, so that no file pays for the lists.
    bool read = false;
    REQUIRE(loads->settled([&](folder_scene_rows& rows) -> row_answer<const square_ground*> {
        if (!std::exchange(read, true))
            return not_loaded{.squares = {{1, 0}}, .reach = {{square, 0}}};
        return rows.ground({1, 0});
    }) != nullptr);
    constexpr std::array roles{surface_role::support_floor};
    const auto x = static_cast<float>(metres), z = static_cast<float>(south);
    const space_scope scope{{0, 0}, {x - 1, z - 1}, {x + 2, z + 1}, {}, {}, roles, {}, {}};
    membership_rect window;
    REQUIRE_FALSE(scope_rectangle(scope, window));
    const auto lines_found = [&](const auto& answer) {
        using list = std::variant_alternative_t<0, std::remove_cvref_t<decltype(answer)>>;
        REQUIRE(std::holds_alternative<list>(answer));
        CHECK(std::get<list>(answer).size() == lines.size());
    };
    {
        const charge_watch watch(loads->budget());
        const auto found = ground.over(window);
        lines_found(found);
        // The caller keeps the answer.
        const auto kept = std::get<std::vector<record_ref>>(found).capacity() * sizeof(record_ref);
        CHECK(watch.uncharged() <= small_change + static_cast<std::ptrdiff_t>(kept));
    }
    const std::array floors{ground.surface("floor")};
    auto opened = ground.open(scope, {.floors = floors});
    REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(opened));
    const charge_watch watch(loads->budget());
    lines_found(std::get<std::unique_ptr<acquisition_source>>(opened)->stored_over(window));
    CHECK(watch.uncharged() <= small_change);
}

TEST_CASE("the buildings and objects of a window charge what they take") {
    const map_trace::scratch_folder made;
    const dense_world world(made.path, {2, 2, 600});
    const auto many = made.path.u8string();
    const auto models = models_of("yard");
    struct window {
        std::string folder;
        scene_box box;
        std::shared_ptr<const verified_assets> models;
    };
    const scene_row_filter all{nullptr, [](const void*, const scene_resource&) noexcept { return true; }};
    constexpr auto channels = scene_channels::all;
    // Many objects whose model brings a floor, and markers, in a square without a building, whose charge is large. One
    // such object stands nearly alone in another square.
    const auto yard_map = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
    std::string decks, markers;
    for (int n = 1000; n < 1150; ++n) {
        const auto id = std::to_string(n);
        decks.append(n == 1000 ? "" : ",").append(R"({"id":"deck-)").append(id).append(R"(","kind":"deck","x":)");
        decks.append(std::to_string(n == 1000 ? -30 : -5 - n % 50)).append(n == 1000 ? R"(,"z":-30)" : R"(,"z":50)");
        decks.append(R"(,"y":9,"yaw":0,"scale":1,"tags":[],)");
        decks.append(R"("assetId":"deck"})");
        markers.append(n == 1000 ? "" : ",").append(R"({"payloadVersion":1,"id":"marker-)").append(id);
        markers.append(R"(","name":"Marker )")
            .append(id)
            .append(R"(","position":{"x":)")
            .append(std::to_string(-5 - n % 50));
        markers.append(R"(,"y":1,"z":40},"yawRadians":0,"role":"entrance","enabled":true,"tags":[]})");
    }
    const map_trace::scratch_folder crowded;
    const auto crowd = both_formats::converted(
        with_rows(with_rows(yard_map, {"placements", decks}), {"markers", markers}), crowded.path, models);
    // A link that leads to many groups in other squares. Then two maps with nothing but an object that has a large
    // model, or two buildings of which one has such an object.
    std::string groups, names;
    for (int n = 1'000; n < 1'600; ++n) {
        const auto id = "group-" + std::to_string(n);
        groups.append(n == 1'000 ? "" : ",").append(R"({"id":")").append(id).append(R"(","rooms":[]})");
        names.append(n == 1'000 ? "" : ",").append(R"({"scope":"World","kind":"RoofGroup","id":")").append(id);
        names.append("\"}");
    }
    constexpr std::string_view deck_row =
        R"({"id":"broad","kind":"deck","x":-30,"z":-30,"y":0,"yaw":0,"scale":1,"tags":[],"assetId":"deck"})";
    constexpr std::string_view roof_row =
        R"({"id":"far-roof","kind":"roof","x":-40,"z":-40,"y":3,"yaw":0,"scale":1,"tags":[],"assetId":"roof"})";
    constexpr std::string_view far_roof = R"({"scope":"World","kind":"Placement","id":"far-roof"})";
    std::string intent(R"("buildingIntent":{"payloadVersion":1,"roofLinks":[{"id":"far-link","roof":)");
    intent.append(far_roof)
        .append(R"(,"rooms":[],"groups":[)")
        .append(names)
        .append(R"(],"aboveY":3}],"roofGroups":[)");
    intent.append(groups).append(R"(],"lights":[],"markers":[],"roofs":[)").append(far_roof);
    intent.append(R"(],"storeys":[]},"supportRecipe":)");
    // The yard keeps the hash of its deck, so this is another map.
    const auto river = canonical_line(read_bytes("fixtures/map/maps/river/whole.json"));
    const auto broad_models = yard_models_with({{"assets/deck-support", deck_of_patches(300)}});
    const auto& root = *broad_models->graph().roots().front();
    const auto root_row = std::string(R"([{"id":")").append(root.id).append(R"(","path":")").append(root.path);
    const auto own_river = changed(river, {value_of(river, "nativeAssets"),
                                           root_row + R"(","payloadVersion":1,"sha256":")" + root.sha256 + "\"}]"});
    const auto yard_prefabs = value_of(yard_map, "prefabs");
    // A canopy needs nothing around it. The second one has a deck in the place of its table, so its layout is not the
    // one of the first.
    const auto hash = value_of(canonical_items(value_of(yard_prefabs, "instances"))[3], "resourceSha256");
    std::string canopies;
    for (const std::string_view name : {"plain", "with-deck"}) {
        const auto has_deck = name == "with-deck";
        canopies.append(has_deck ? "," : "").append(R"({"id":")").append(name).append(R"(","resourceId":"canopy",)");
        canopies.append(R"("resourceSha256":)").append(hash).append(R"(,"transform":{"position":{"x":)");
        canopies.append(has_deck ? "9" : "2").append(R"(,"y":0,"z":-3},"yawRadians":0,"scale":1},)");
        canopies.append(R"("bindings":{"entries":[)");
        struct bound {
            std::string_view kind;
            std::string_view key;
            bool of_deck;
        };
        for (const auto& [kind, key, of_deck] : {bound{"Light", "item/glow-light/glow", true},
                                                 {"Light", "lamp", false},
                                                 {"Marker", "entry", false},
                                                 {"Placement", "item", false},
                                                 {"Placement", "roof", false},
                                                 {"Surface", "item/deck-support/floor", true}}) {
            if (of_deck && !has_deck)
                continue;
            canopies.append(canopies.ends_with('[') ? "" : ",").append(R"({"child":{"kind":")").append(kind);
            canopies.append(R"(","key":")").append(key).append(R"("},"worldId":")").append(name).append("/");
            // Two markers of a map may not have one name.
            canopies.append(key)
                .append(R"(","numericId":null,"removed":)")
                .append(kind == "Marker" ? "true}" : "false}");
        }
        canopies.append(R"(]},"overrides":[{"type":"Remove","child":{"kind":"Marker","key":"entry"}})");
        if (has_deck)
            canopies.append(R"(,{"type":"Placement","child":{"kind":"Placement","key":"item"},"assetId":"deck"})");
        canopies.append("]}");
    }
    const auto prefabs = std::string(R"("prefabs":{"payloadVersion":1,"expansionVersion":)")
                             .append(value_of(yard_prefabs, "expansionVersion"))
                             .append(R"(,"instances":[)")
                             .append(canopies)
                             .append(R"(],"transfers":[],"attachments":[]},"supportRecipe":)");
    const map_trace::scratch_folder linked, broad, built;
    const auto linked_map = both_formats::converted(
        changed(with_rows(own_river, {"placements", roof_row}), {R"("supportRecipe":)", intent}), linked.path,
        broad_models);
    const auto broad_map =
        both_formats::converted(with_rows(own_river, {"placements", deck_row}), broad.path, broad_models);
    const auto built_map =
        both_formats::converted(changed(own_river, {R"("supportRecipe":)", prefabs}), built.path, broad_models);
    for (const auto& asked : {window{"fixtures/map/format-10/yard", {-64, -64, -64, 64, 64, 64}, models},
                              window{{many.begin(), many.end()}, {1, -64, 1, 127, 64, 127}, models},
                              window{crowd, {-64, -64, -64, 64, 64, 64}, models},
                              window{linked_map, {-63, -64, -63, -1, 64, -1}, broad_models},
                              window{broad_map, {-63, -64, -63, -1, 64, -1}, broad_models},
                              window{built_map, {-16, -64, -16, 32, 64, 16}, broad_models}}) {
        CAPTURE(asked.folder);
        const auto before = counted::live_bytes();
        std::uint64_t most = 0, owners = 0, uncharged = 0;
        const auto ask = [&](folder_scene_loads& loads) {
            loads.prepare_once(asked.box);
            const auto rows =
                loads.settled([&](folder_scene_rows&) { return loads.owners().touching(asked.box, channels, all); });
            REQUIRE_FALSE(rows.empty());
            std::set<std::string_view> owned;
            for (const auto* row : rows)
                owned.insert(*row->owner);
            // A check keeps what its expression throws, and the limit has to get out of here.
            for (const auto name : owned) {
                const auto* owner = loads.settled([&](folder_scene_rows&) { return loads.owners().owner(name); });
                CHECK(owner != nullptr);
            }
            const auto* roofs = loads.settled([&](folder_scene_rows&) { return loads.owners().roofs(); });
            CHECK(roofs != nullptr);
        };
        {
            folder_scene_loads loads(asked.folder, asked.models, 1ULL << 40U);
            loads.prepare_once(asked.box);
            static_cast<void>(loads.settled(
                [&](folder_scene_rows& rows) { return rows.touching(asked.box, scene_channels::terrain); }));
            // The ground is charged by now, so nothing else pays for the owners.
            const charge_watch watch(loads.budget());
            ask(loads);
            owners = loads.budget().used();
            uncharged = watch.uncharged();
            CHECK(uncharged <= small_change);
        }
        CHECK(counted::live_bytes() == before);
        {
            folder_scene_loads loads(asked.folder, asked.models, 1ULL << 40U);
            ask(loads);
            most = loads.budget().peak();
        }
        for (const std::uint64_t less : {std::uint64_t{0}, std::uint64_t{1}}) {
            std::optional<scene_status> refused;
            try {
                folder_scene_loads loads(asked.folder, asked.models, most - less);
                ask(loads);
            } catch (const scene_refused& ended) {
                refused = ended.status;
            }
            CHECK(refused == (less == 0 ? std::nullopt : std::optional(scene_status::capacity_exceeded)));
        }
        CHECK(counted::live_bytes() == before);
        MESSAGE("uncharged at most " << uncharged << " bytes beside " << owners);
    }
    // The edges of the link stand in two lists for a moment, and a budget with room for one and a half is not enough.
    for (const std::uint64_t halves : {3, 6}) {
        CAPTURE(halves);
        folder_scene_loads loads(linked_map, broad_models, 1ULL << 40U);
        const auto row = [&](scene_dependency_key key) {
            return loads.settled([&](folder_scene_rows&) { return loads.owners().row(key); });
        };
        REQUIRE(row({"RoofLink", "far-link"}) != nullptr);
        REQUIRE(row({"RoofGroup", "group-1000"}) != nullptr);
        // This question reads the pages that the edges need too.
        REQUIRE(loads.settled([&](folder_scene_rows&) { return loads.owners().roofs(); }) != nullptr);
        constexpr auto list = std::uint64_t{3} * 600 * sizeof(std::string_view);
        const budget_room taken(loads.budget(), loads.budget().left() - halves * list / 2);
        std::optional<scene_status> refused;
        try {
            const auto* owner =
                loads.settled([&](folder_scene_rows&) { return loads.owners().owner("RoofLink:far-link"); });
            CHECK(owner != nullptr);
        } catch (const scene_refused& ended) {
            refused = ended.status;
            REQUIRE(ended.detail);
            // No file was the one without room.
            CHECK(ended.detail->path().view() == "world.jsonl");
        }
        CHECK(refused == (halves == 6 ? std::nullopt : std::optional(scene_status::capacity_exceeded)));
    }
}

TEST_CASE("the rooms of a building that end at ground of the map charge what they take") {
    // Both maps have the same rooms with the same cells. Only those of the first one end under a ceiling of the map,
    // and so only they stay in a list.
    std::string cells("[");
    for (std::int64_t cell = 0; cell < slot_cells_per_side * slot_cells_per_side; ++cell)
        cells.append(cell == 0 ? "" : ",").append(std::to_string(cell));
    cells.append("]");
    const auto stored = map_of_window({"fixtures/map/scene-windows-slots.tsv", "StairsOnACeilingOfABuilding"});
    const auto instances = canonical_items(value_of(value_of(stored, "prefabs"), "instances"));
    const auto cellar =
        std::ranges::find(instances, R"("near-building")", [](auto row) { return value_of(row, "id"); });
    REQUIRE(cellar != instances.end());
    constexpr std::array<text_change, 4> open_rooms{
        {{R"("lower":{"kind":0,"surfaceId":"cellar-floor",)", R"("lower":{"kind":3,"surfaceId":null,)"},
         {R"("upper":{"kind":1,"surfaceId":"vault",)", R"("upper":{"kind":3,"surfaceId":null,)"},
         {R"({"path":"/value/lower/surfaceId","target":{"scope":"Local","kind":"Surface","id":"cellar-floor"}},)", ""},
         {R"(,{"path":"/value/upper/surfaceId","target":{"scope":"World","kind":"Surface","id":"vault"}})", ""}}};
    const auto with_rooms = [&](bool under_the_map) {
        auto building = std::string(*cellar);
        for (const bool of_bindings : {true, false}) {
            const auto items = canonical_items(of_bindings ? value_of(value_of(*cellar, "bindings"), "entries")
                                                           : value_of(*cellar, "overrides"));
            const auto room = std::ranges::find_if(items, [](std::string_view item) {
                return value_of(value_of(item, "child"), "key") == R"("cellar-cells")";
            });
            REQUIRE(room != items.end());
            auto one = std::string(*room);
            if (!of_bindings) {
                one = changed(std::move(one), {"[0]", cells});
                if (!under_the_map)
                    for (const auto& change : open_rooms)
                        one = changed(std::move(one), change);
            }
            std::string many;
            for (int n = 1'000; n < 1'040; ++n)
                many.append(n == 1'000 ? "" : ",")
                    .append(changed_everywhere(one, {"cellar-cells", "cellar-cells-" + std::to_string(n)}));
            building = changed(std::move(building), {*room, many});
        }
        return with_floor_digests(changed(stored, {*cellar, building}));
    };
    struct taken {
        std::ptrdiff_t live;
        std::ptrdiff_t charged;
        std::size_t rooms;
    };
    const auto models = models_of("yard");
    const auto ask = [&](bool under_the_map) {
        const map_trace::scratch_folder place;
        const auto folder = both_formats::converted(with_rooms(under_the_map), place.path, models);
        const auto before = counted::live_bytes();
        folder_scene_loads loads(folder, models, 1ULL << 40U);
        const auto* owner =
            loads.settled([&](folder_scene_rows&) { return loads.owners().owner("Prefab:near-building"); });
        REQUIRE(owner != nullptr);
        return taken{counted::live_bytes() - before, static_cast<std::ptrdiff_t>(loads.budget().used()),
                     owner->footprints.size()};
    };
    const auto ended = ask(true), open = ask(false);
    REQUIRE(ended.rooms == 40);
    REQUIRE(open.rooms == 0);
    CHECK(ended.live - open.live <= ended.charged - open.charged + small_change);
}

TEST_CASE("the plants of a window charge what they take") {
    // Four hundred chunks in two regions, and a layer with many rules.
    std::string chunks, rules;
    const auto density = std::string(1365, '/') + "w==";
    for (int z = 0; z < 20; ++z)
        for (int x = 0; x < 20; ++x)
            chunks.append(chunks.empty() ? "" : ",")
                .append(R"({"x":)")
                .append(std::to_string(x))
                .append(R"(,"z":)")
                .append(std::to_string(z))
                .append(R"(,"density":")")
                .append(density)
                .append("\"}");
    for (int n = 1000; n < 2500; ++n)
        rules.append(rules.empty() ? "" : ",")
            .append(R"({"id":"rule-)")
            .append(std::to_string(n))
            .append(R"(","assetId":"item","kind":"Solid","footprint":{"minX":-1,"minZ":-1,"maxX":1,"maxZ":1}})");
    const auto yard_map = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
    auto text = changed(yard_map, {R"("width":32,"depth":16)", R"("width":640,"depth":640)"});
    text = changed(std::move(text), {R"("clearanceRules":[])", R"("clearanceRules":[)" + rules + "]"});
    const auto layer = canonical_items(value_of(value_of(yard_map, "foliage"), "layers")).front();
    text = changed(std::move(text), {value_of(layer, "chunks"), "[" + chunks + "]"});
    const map_trace::scratch_folder place;
    const auto models = models_of("yard");
    const auto folder = both_formats::converted(text, place.path, models);
    constexpr scene_box box{-64, -64, -64, 200, 64, 200};
    check_plant_charges(folder, models, [&](folder_scene_loads& loads) {
        const auto found = loads.settled([&](folder_scene_rows&) { return loads.chunks().touching(box); });
        CHECK(found.size() == 400);
    });
    const auto before = counted::live_bytes();
    {
        // The layers are made when the map opens, and its root pays for far more than it takes.
        folder_budget budget;
        const auto opened = map_folder::open(folder, budget);
        REQUIRE(std::holds_alternative<map_folder>(opened));
        const auto& map = std::get<map_folder>(opened);
        const auto root = root_of_settings(map.settings(), budget);
        folder_squares squares(map, budget);
        folder_reading reading(squares, budget);
        const auto charged = budget.used();
        const auto live = counted::live_bytes();
        const folder_plant_chunks layers(map, *root, models->graph(), reading, budget);
        CHECK(counted::live_bytes() - live <= static_cast<std::ptrdiff_t>(budget.used() - charged));
    }
    CHECK(counted::live_bytes() == before);
}

TEST_CASE("what plants make room for is charged with its masks, its owners and its floors") {
    // Objects whose model brings a floor, each with masks and a ground of its own, and masks of a floor of map.json.
    constexpr int count = 600;
    std::string decks, masks, grounds, rules;
    constexpr std::string_view wide = R"("minX":-1,"minZ":-1,"maxX":70,"maxZ":1)";
    const auto mask = [&](std::string_view id, std::string_view kind, std::string_view owner, std::string_view place) {
        masks.append(masks.empty() ? "" : ",").append(R"({"id":")").append(id);
        masks.append(R"(","owner":{"scope":"World","kind":")").append(kind).append(R"(","id":")").append(owner);
        masks.append(R"("},"support":{"kind":"Surface","surfaceId":"exterior"},"kind":"Solid",)");
        masks.append(R"("footprint":{)").append(place).append("}}");
    };
    for (int n = 0; n < count; ++n) {
        const auto id = "deck-" + std::to_string(1000 + n);
        decks.append(n == 0 ? "" : ",").append(R"({"id":")").append(id).append(R"(","kind":"deck","x":)");
        decks.append(std::to_string(-5 - n % 12)).append(R"(,"z":50,"y":9,"yaw":0,"scale":1,"tags":[],)");
        decks.append(R"("assetId":"deck"})");
        grounds.append(n == 0 ? "" : ",").append(R"({"owner":{"scope":"World","kind":"Placement","id":")").append(id);
        grounds.append(R"("},"support":{"kind":"Surface","surfaceId":"exterior"}})");
        mask("mask-" + id, "Placement", id, wide);
        mask("mask-floor-" + std::to_string(1000 + n), "Surface", "exterior", wide);
    }
    // One mask stands alone in its square, which has little else that could hide what its layer takes.
    mask("mask-lonely", "Surface", "exterior", R"("minX":10,"minZ":10,"maxX":11,"maxZ":11)");
    // Every rule looks for a mark of its own.
    for (int n = 1000; n < 3400; ++n) {
        rules.append(rules.empty() ? "" : ",").append(R"({"id":"rule-)").append(std::to_string(n));
        rules.append(R"(","assetId":"item","placementTag":"tag-)").append(std::to_string(n));
        rules.append(R"(","kind":"Solid","footprint":{"minX":-1,"minZ":-1,"maxX":1,"maxZ":1}})");
    }
    auto text = changed(canonical_line(read_bytes("fixtures/map/maps/yard/whole.json")),
                        {R"("exceptionMasks":[])", R"("exceptionMasks":[)" + masks + "]"});
    text = changed(std::move(text), {R"("ownerSupports":[])", R"("ownerSupports":[)" + grounds + "]"});
    text = changed(std::move(text), {R"("clearanceRules":[])", R"("clearanceRules":[)" + rules + "]"});
    const map_trace::scratch_folder place;
    const auto models = models_of("yard");
    const auto folder = both_formats::converted(with_rows(std::move(text), {"placements", decks}), place.path, models);
    const khaoz::fp::FpScope scope;
    const auto area = [&](foliage_bounds bounds) {
        membership_rect exact{};
        REQUIRE(scope_rectangle(foliage_scope(bounds, {}), exact) == exact_status::ok);
        return exact;
    };
    const auto around_decks = area({-64, 40, 2, 60}), around_floor = area({-2, -2, 2, 2});
    const auto ask = [&](folder_scene_loads& loads) {
        const auto& layer = filled_layer(loads, "moss");
        std::vector<std::uint32_t> placements, owners;
        const auto step = [](void*, std::size_t) {};
        const foliage_owner_queries queries{{placements, 1, nullptr, step}, {owners, 1, nullptr, step}};
        // The chunk in the west and south of this one has the decks.
        const auto floors =
            loads.settled([&](folder_scene_rows&) { return loads.plants().floors_for(scope, layer, {-2, 6}); });
        CHECK(floors.floors.size() > count / 2);
        const auto asked = [&](const membership_rect& where) {
            return loads
                .settled([&](folder_scene_rows&) { return loads.plants().owners_for(scope, layer, where, &queries); })
                .size();
        };
        // A check would catch the end that the last run waits for.
        const auto by_decks = asked(around_decks), by_floor = asked(around_floor);
        CHECK(by_decks >= 2 * count);
        CHECK(by_floor >= count);
        const auto describe = [&] {
            return loads.settled([&](folder_scene_rows&) {
                return row_answer<const foliage::layer*>(&loads.plants().described(layer, queries));
            });
        };
        const auto& all = *describe();
        CHECK(all.masks.size() == 2 * count);
        CHECK(all.owners.size() == count);
        // The same plan again costs nothing more.
        const auto used = loads.budget().used();
        describe();
        CHECK(loads.budget().used() == used);
    };
    check_plant_charges(folder, models, ask);

    // The charge for what is loaded is far above what it takes, and it would hide what is missing later.
    folder_scene_loads loads(folder, models, 1ULL << 40U);
    constexpr scene_box whole{-64, -64, -64, 64, 64, 64};
    const auto squares =
        loads.settled([&](folder_scene_rows& rows) { return rows.reached(whole, scene_channels::all); });
    const auto check = [&](std::string_view question, const auto& work) {
        CAPTURE(question);
        const charge_watch watch(loads.budget());
        work();
        CHECK(watch.uncharged() <= small_change);
    };
    // The square with the fewest rows comes first, because the first one also takes the rules.
    REQUIRE(std::ranges::find(squares, square_place{0, 0}) != squares.end());
    check("a small square", [&] { static_cast<void>(loads.owners().at({0, 0})); });
    for (const auto square : squares)
        check("a square", [&] { static_cast<void>(loads.owners().at(square)); });
    // Each question alone, because an answer that is gone stays charged.
    const auto& layer = filled_layer(loads, "moss");
    std::vector<std::uint32_t> placements, owners;
    const auto step = [](void*, std::size_t) {};
    const foliage_owner_queries queries{{placements, 1, nullptr, step}, {owners, 1, nullptr, step}};
    check("owners", [&] {
        static_cast<void>(loads.settled(
            [&](folder_scene_rows&) { return loads.plants().owners_for(scope, layer, around_decks, &queries); }));
    });
    check("the layer", [&] { static_cast<void>(loads.plants().described(layer, queries)); });
    check("floors", [&] {
        static_cast<void>(
            loads.settled([&](folder_scene_rows&) { return loads.plants().floors_for(scope, layer, {-2, 6}); }));
    });
}

TEST_CASE("a window of a map folder reports every failed allocation") {
    struct asked_window {
        std::string folder;
        std::string_view models;
        ground_box box;
        scene_channels channels;
        /// Every place counts, and a step that grows keeps the test short.
        std::size_t step;
    };
    const auto store = patch_key("floor", 1, -1);
    const map_copy wall("river");
    store_over_nothing(wall,
                       {chain("foot", store, {{200, -32}, {204, -32}}), chain("head", store, {{200, -36}, {204, -36}}),
                        R"({"type":"strip","id":"wall","lowerChain":{"id":"foot","anchor":)" + store +
                            R"(},"upperChain":{"id":"head","anchor":)" + store + R"(},"facing":2,"materialId":1})"});
    // The floors of the second window are turned and moved, and stand in a square. The third one has no ground.
    for (const auto& [folder, name, box, channels, step] :
         {asked_window{"fixtures/map/format-10/river", "river", {-8, -8, 16, 12}, scene_channels::terrain, 64},
          asked_window{"fixtures/map/format-10/yard", "yard", {0, -32, 48, 0}, scene_channels::all, 12},
          asked_window{wall.place(), "river", {201, 33, 202, 34}, scene_channels::all, 64}}) {
        CAPTURE(folder);
        const auto models = models_of(name);
        const auto scope = scope_of(box, channels);
        const auto present = [&](const std::shared_ptr<const folder_scene_source>& source) {
            const auto scene = acquire_scene(scene_manifest{}, source, scope, {});
            std::vector<std::string> rows{"status " + std::to_string(static_cast<int>(scene.status))};
            for (const auto& row : scene.witness.present)
                rows.push_back(row.kind + " " + row.id);
            if (scene.scene)
                for (const auto& row : scene.scene->surface_view().records)
                    rows.push_back("holds " + std::string(row.reference.id));
            return rows;
        };
        const auto opened_source = [&] {
            return std::get<std::shared_ptr<const folder_scene_source>>(
                folder_scene_source::open(folder, models, 1ULL << 40U));
        };
        const auto whole = present(opened_source());
        REQUIRE(whole.size() > 4);
        const auto starved = std::to_string(static_cast<int>(scoped_scene_status::out_of_memory));
        std::size_t ended = 0;
        for (std::size_t allowed = 0;; allowed += 1 + allowed / step) {
            CAPTURE(allowed);
            const auto before = counted::live_bytes();
            bool failed = false;
            {
                counted::fail_allocation_after(allowed);
                auto opened = folder_scene_source::open(folder, models, 1ULL << 40U);
                if (const auto* failure = std::get_if<folder_failure>(&opened)) {
                    failed = !counted::allocation_failure_pending();
                    counted::cancel_allocation_failure();
                    REQUIRE(failed);
                    CHECK(failure->fault == folder_fault::out_of_memory);
                } else {
                    const auto source = std::get<std::shared_ptr<const folder_scene_source>>(opened);
                    const auto scene = acquire_scene(scene_manifest{}, source, scope, {});
                    failed = !counted::allocation_failure_pending();
                    counted::cancel_allocation_failure();
                    CHECK((scene.scene == nullptr) == failed);
                    CHECK((!failed || scene.status == scoped_scene_status::out_of_memory));
                    // A source that found no memory never gives a part of the map for the whole of it.
                    const bool is_over = source->ended() != nullptr;
                    ended += is_over ? 1 : 0;
                    const auto again = present(source);
                    CHECK(again.front() == (is_over ? "status " + starved : whole.front()));
                    CHECK((is_over || again == whole));
                }
            }
            CHECK(counted::live_bytes() == before);
            if (!failed)
                break;
        }
        CHECK(ended > 0);
    }
}

TEST_CASE("the floors of a square that found no memory still stand where the map has moved them") {
    folder_budget budget;
    const auto opened = map_folder::open(yard, budget);
    REQUIRE(std::holds_alternative<map_folder>(opened));
    const auto& map = std::get<map_folder>(opened);
    const auto root = root_of_settings(map.settings(), budget);
    folder_squares squares(map, budget);
    constexpr square_place home{0, -1};
    REQUIRE_FALSE(squares.load(home).has_value());
    const auto stands = [&](folder_scene_rows& rows) {
        std::vector<std::array<double, 3>> found;
        const khaoz::fp::FpScope scope;
        const auto* ground = rows.ground(home);
        REQUIRE(ground != nullptr);
        const auto& places = rows.places();
        for (const auto& floor : ground->floors) {
            const auto place = places.of(floor.ground.id);
            REQUIRE(place < places.count());
            const auto corner = places.point({}, {place, 0});
            found.push_back({corner.x.to_double(scope), corner.z.to_double(scope), places.scale(place)});
        }
        return found;
    };
    folder_reading whole_reading(squares, budget);
    folder_scene_rows whole_rows(map, *root, whole_reading, budget);
    const auto whole = stands(whole_rows);
    REQUIRE(whole.size() == 5);
    CHECK(whole.front() == std::array<double, 3>{12.25, -3.125, 1.2000000476837158});
    for (std::size_t allowed = 0;; ++allowed) {
        CAPTURE(allowed);
        folder_reading reading(squares, budget);
        folder_scene_rows rows(map, *root, reading, budget);
        bool reported = false;
        counted::fail_allocation_after(allowed);
        try {
            static_cast<void>(rows.ground(home));
        } catch (const std::bad_alloc&) {
            reported = true;
        } catch (const refusal_error& failure) {
            reported = failure.detail.reason == refusal_reason::out_of_memory;
        }
        const bool failed = !counted::allocation_failure_pending();
        counted::cancel_allocation_failure();
        CHECK(reported == failed);
        CHECK(stands(rows) == whole);
        if (!failed)
            break;
    }
}

TEST_CASE("a square that found no memory was not looked at") {
    folder_budget budget(100'000'000);
    const auto opened = map_folder::open(yard, budget);
    REQUIRE(std::holds_alternative<map_folder>(opened));
    const auto& map = std::get<map_folder>(opened);
    folder_squares squares(map, budget);
    const auto left = budget.left();
    REQUIRE(budget.charge(left));
    const auto failure = squares.load(square_place{0, -1});
    CHECK((failure && failure->fault == folder_fault::over_budget));
    CHECK(squares.state({0, -1}) == square_state::not_loaded);
    // The region page fits now, and the row of one piece does not.
    budget.release(50'000);
    const auto later = squares.load(square_place{0, -1});
    CHECK((later && later->fault == folder_fault::over_budget && later->file.kind == folder_kind::things));
    CHECK(squares.state({0, -1}) == square_state::not_loaded);
    budget.release(left - 50'000);
    CHECK_FALSE(squares.load(square_place{0, -1}).has_value());
    CHECK(squares.state({0, -1}) == square_state::loaded);

    // The system can run out of memory too, at any place.
    for (std::size_t allowed = 0;; allowed += 1 + allowed / 16) {
        CAPTURE(allowed);
        folder_budget enough;
        folder_squares again(map, enough);
        counted::fail_allocation_after(allowed);
        const auto lacking = again.load(square_place{0, -1});
        const bool failed = !counted::allocation_failure_pending();
        counted::cancel_allocation_failure();
        if (!failed) {
            CHECK_FALSE(lacking.has_value());
            break;
        }
        CHECK((lacking && lacking->fault == folder_fault::out_of_memory));
        CHECK(again.state({0, -1}) == square_state::not_loaded);
        CHECK_FALSE(again.load(square_place{0, -1}).has_value());
    }
}

TEST_CASE("memory is refused before it is taken") {
    check_limit([](folder_budget& budget) { return map_folder::open(yard, budget); });
    folder_budget first;
    const auto opened = map_folder::open(yard, first);
    REQUIRE(std::holds_alternative<map_folder>(opened));
    const auto& map = std::get<map_folder>(opened);
    check_limit([&](folder_budget& budget) { return map.region({0, -1}, budget); });
    check_limit([&](folder_budget& budget) { return map.reach({0, 0}, budget); });
    check_limit([&](folder_budget& budget) { return map.models(budget); });
    check_limit([&](folder_budget& budget) { return map.places({0, -1}, budget); });
    check_limit([&](folder_budget& budget) { return map.ids(0, budget); });
    check_limit([&](folder_budget& budget) { return map.numbers_with(1, budget); });
}

TEST_CASE("opening a map reads nothing of its regions") {
    const map_copy copy("yard");
    folder_budget whole;
    REQUIRE_FALSE(fault_of(map_folder::open(copy.place(), whole)).has_value());
    std::filesystem::remove_all(copy.path("pages"));
    std::filesystem::remove_all(copy.path("pieces"));
    folder_budget bare;
    REQUIRE_FALSE(fault_of(map_folder::open(copy.place(), bare)).has_value());
    CHECK(bare.peak() == whole.peak());
    CHECK(bare.used() == whole.used());
}

TEST_CASE("a world costs only the pages that are read, however many squares it has") {
    struct cost {
        folder_reads reads;
        /// What the allocator has given and what the budget was charged.
        std::int64_t live = 0;
        std::int64_t charged = 0;

        bool operator==(const cost&) const = default;
    };
    struct costs {
        cost opening;
        cost window;
    };
    // The settings and the models are the same in all of them, and so are the regions of the window.
    const auto measure = [](const world_size& size) {
        const made_world world(size);
        const auto place = world.place();
        folder_budget budget;
        const auto before = counted::live_bytes();
        const auto opened = map_folder::open(place, budget);
        REQUIRE(std::holds_alternative<map_folder>(opened));
        const auto& map = std::get<map_folder>(opened);
        const auto open = counted::live_bytes();
        CHECK(map.reads() == folder_reads{2, world.opening_bytes});
        CHECK(budget.used() == map.retained_bytes());
        const auto rows = static_cast<std::ptrdiff_t>(map.start().regions.size() * sizeof(region_entry));
        costs all;
        all.opening = {{2, 0}, open - before - rows, static_cast<std::int64_t>(budget.used()) - rows};

        // Four squares on the corner of four regions. Each is reached from its neighbour, so eight are read.
        const auto charged = static_cast<std::int64_t>(budget.used());
        const auto window = load_window(map, {{7, 7}, {8, 8}}, budget);
        REQUIRE_FALSE(fault_of(window).has_value());
        CHECK(window.squares->all().size() == 8);
        const auto after = map.reads();
        all.window = {{after.files - 2, after.bytes - world.opening_bytes},
                      counted::live_bytes() - open,
                      static_cast<std::int64_t>(budget.used()) - charged};
        return all;
    };
    const auto small = measure({2, 64});
    const auto large = measure({12, 64});
    const auto sparse = measure({12, 1});
    CHECK(small.opening.live > 0);
    CHECK(small.window.reads.files == 16);
    for (const auto& other : {large, sparse}) {
        // Beside one row for each region on the start page nothing is larger.
        CHECK(other.opening == small.opening);
        CHECK(other.window == small.window);
    }
}

/// Whether a call says that memory ran out. If not, it must give the answer that it gives with enough memory.
template <typename Call>
bool tells_of_memory(std::string_view name, const Call& call, std::optional<folder_fault> expected) {
    folder_budget budget;
    const auto answer = call(budget);
    const auto fault = fault_of(answer);
    if (fault != expected && fault != folder_fault::out_of_memory) {
        counted::cancel_allocation_failure();
        const auto found = std::string(name) + " answers " + words_of(answer);
        FAIL(found);
    }
    return fault == folder_fault::out_of_memory;
}

/// Lets each allocation of a call fail in turn.
template <typename Call>
void fail_each(std::string_view name, const Call& call, std::optional<folder_fault> expected = std::nullopt) {
    counted::fail_each_allocation([] {}, [&] { return tells_of_memory(name, call, expected); });
}

TEST_CASE("a map reports every failed allocation") {
    const map_copy copy("yard");
    // No library keeps a name of this length without memory of its own.
    copy.edit("map.json", {"assets/manifest", "assets/a-manifest-with-a-long-name"});
    const auto place = copy.place();
    fail_each("open", [&](folder_budget& budget) { return map_folder::open(place, budget); });
    folder_budget first;
    auto opened = map_folder::open(place, first);
    REQUIRE(std::holds_alternative<map_folder>(opened));
    const auto& map = std::get<map_folder>(opened);
    const auto deck_models = models_of("yard");
    fail_each("the models", [&](folder_budget& budget) -> folder_answer<bool> {
        if (auto failure = std::get<map_folder>(opened).check_models(*deck_models, budget))
            return *std::move(failure);
        return true;
    });
    fail_each("region", [&](folder_budget& budget) { return map.region({0, -1}, budget); });
    fail_each("reach", [&](folder_budget& budget) { return map.reach({0, 0}, budget); });
    fail_each("models", [&](folder_budget& budget) { return map.models(budget); });
    fail_each("places", [&](folder_budget& budget) { return map.places({0, -1}, budget); });
    fail_each("ids", [&](folder_budget& budget) { return map.ids(0, budget); });
    fail_each("numbers", [&](folder_budget& budget) { return map.numbers_with(1, budget); });
    fail_each("a name", [&](folder_budget& budget) { return map.find_name("canopy/roof", budget); });
    const auto loading = [&](const auto& load) {
        return [&map, load](folder_budget& budget) {
            folder_squares squares(map, budget);
            return loaded{nullptr, load(squares)};
        };
    };
    fail_each("a square", loading([](folder_squares& squares) { return squares.load(square_place{-1, -1}); }));
    fail_each("a window",
              loading([](folder_squares& squares) { return squares.load(square_window{{0, -4}, {0, -4}}); }));
    fail_each("plants", loading([](folder_squares& squares) { return squares.load_plants({{-1, -1}, {-1, -1}}, 0); }));
}

TEST_CASE("a lack of memory never makes a file look damaged or a map look lost") {
    const map_copy copy("yard");
    folder_budget first;
    const auto opened = map_folder::open(copy.place(), first);
    REQUIRE(std::holds_alternative<map_folder>(opened));
    const auto read = [&](folder_budget& budget) { return std::get<map_folder>(opened).region({0, -1}, budget); };
    constexpr std::string_view page = "pages/r_0_-1.region.jsonl";
    const auto good = copy.read(page);
    copy.write({page, changed(good, {"\"x\":", "\"z\":"})});
    fail_each("a damaged page", read, folder_fault::wrong_hash);
    copy.write({page, good});

    copy.edit("pieces/s_0_-1.things.jsonl", {"\"tower\"", "\"spire\""});
    fail_each("a page that a save has replaced", read, folder_fault::newer_revision);
    // There is room for the page and none to look whether a save ran.
    folder_budget little(copy.read("world.jsonl").size() - 1);
    REQUIRE(copy.read(page).size() < little.left());
    CHECK(fault_of(read(little)) == folder_fault::over_budget);

    std::filesystem::remove(copy.path("world.jsonl"));
    const auto place = copy.place();
    fail_each(
        "a folder without its start page", [&](folder_budget& budget) { return map_folder::open(place, budget); },
        folder_fault::rebuild_needed);
}

TEST_CASE("a lack of memory has one answer, whoever tells it") {
    const auto told_by = [](const std::function<void()>& work) {
        const folder_file file{folder_kind::things, {3, -4}};
        const auto answer = folder_guarded(file, [&]() -> folder_answer<bool> {
            work();
            return true;
        });
        const auto* failure = std::get_if<folder_failure>(&answer);
        REQUIRE(failure != nullptr);
        CHECK(failure->file == file);
        return failure->fault;
    };
    const auto system = [&](std::errc code) {
        const auto thrown = [&] { throw std::system_error(std::make_error_code(code)); };
        const auto about_path = [&] { throw std::filesystem::filesystem_error("", std::make_error_code(code)); };
        const auto fault = told_by(thrown);
        CHECK(told_by(about_path) == fault);
        return fault;
    };
    const auto refused = [&](refusal_reason reason) {
        const auto fault = told_by([&] { throw refusal_error(refusal(reason)); });
        CHECK(told_by([&] { throw digest_refusal_error(refusal(reason)); }) == fault);
        return fault;
    };
    CHECK(told_by([] { throw std::bad_alloc(); }) == folder_fault::out_of_memory);
    CHECK(told_by([] { throw std::length_error(""); }) == folder_fault::out_of_memory);
    CHECK(system(std::errc::not_enough_memory) == folder_fault::out_of_memory);
    CHECK(refused(refusal_reason::out_of_memory) == folder_fault::out_of_memory);
    const refusal none(refusal_reason::out_of_memory), wide(refusal_reason::value_outside_range);
    CHECK(told_by([&] { throw limit_reached(none); }) == folder_fault::out_of_memory);
    CHECK(told_by([&] { throw scene_refused(scene_status::not_representable, none); }) == folder_fault::out_of_memory);

    CHECK(system(std::errc::permission_denied) == folder_fault::unreadable);
    CHECK(refused(refusal_reason::document_read_failed) == folder_fault::malformed);
    CHECK(refused(refusal_reason::reference_missing) == folder_fault::missing_target);
    CHECK(told_by([] { throw not_exact(exact_status::overflow); }) == folder_fault::out_of_range);
    CHECK(told_by([&] { throw limit_reached(wide); }) == folder_fault::out_of_range);
    CHECK(told_by([&] { throw scene_refused(scene_status::not_representable, wide); }) == folder_fault::out_of_range);
    CHECK(told_by([] { throw khaoz::worlddata::json::read_error(); }) == folder_fault::malformed);
    CHECK(told_by([] { throw budget_exceeded(); }) == folder_fault::over_budget);
    CHECK(told_by([] { throw std::runtime_error(""); }) == folder_fault::unreadable);
}

TEST_CASE("making pages charges what it takes and reports a lack of memory") {
    const loose_pieces pieces("fixtures/map/format-10/yard");
    const auto models = models_of("yard");
    const auto write = [&](folder_budget& budget) { return write_pages(pieces.pieces(), models, budget); };
    // The first run fills what the libraries keep.
    folder_budget first;
    REQUIRE_FALSE(fault_of(write(first)).has_value());
    check_charges(write);
    check_limit(write);
    // Each part alone, because the largest one hides what the others forget.
    const auto yard_pieces = pieces.pieces();
    const row_form form(yard_pieces.settings.members());
    folder_buildings buildings(models);
    folder_budget rows;
    const auto& square = *std::ranges::find(yard_pieces.squares, square_place{0, -1}, &square_pieces::place);
    const typed_rows<prefab_set_block> instances(form, square, thing_list::instance, rows);
    const auto build = [&](folder_budget& budget) -> folder_answer<standing_parts> {
        return buildings.building(instances->data().instances.back(), budget);
    };
    REQUIRE_FALSE(fault_of(build(first)).has_value());
    check_charges(build);
    {
        folder_budget one;
        const auto empty = counted::live_bytes();
        const auto parts = build(one);
        CHECK(counted::live_bytes() - empty <= static_cast<std::ptrdiff_t>(one.used()));
    }
    const std::vector<id_entry> names(4'000, id_entry{"\"name\"", {1, 2}, thing_kind::placement, false});
    check_charges(
        [&](folder_budget& budget) -> folder_answer<std::string> { return write_ids(0, "\"yard\"", names, budget); });
    // Areas and what the models of objects bring stand in tables of their own.
    const map_copy crowded("yard");
    constexpr std::string_view crowd = "pieces/s_-1_-1.things.jsonl", placement = R"({"placement":{"id":"post")";
    std::string areas, decks;
    // The long name of an object is the start of two names that its model brings.
    const std::string long_name(1'000, 'x');
    for (int n = 10'000; n < 20'000; ++n) {
        const auto number = std::to_string(n);
        areas.append(R"({"area":{"order":)").append(number).append(R"(,"name":"area )").append(number);
        areas.append(R"(","shape":{"type":"disc","centerX":-2,"centerZ":-20,"radius":4},"tags":[]}})").append("\n\n");
        if (n >= 12'000)
            continue;
        decks.append(R"({"placement":{"id":"deck )").append(number).append(long_name);
        decks.append(R"(","kind":"deck","x":-2,"z":-2,"y":0,"yaw":0,"scale":1,"tags":[],"assetId":"deck"}})");
        decks.append("\n\n");
    }
    crowded.write({crowd, changed(crowded.read(crowd), {placement, areas.append(decks).append(placement)})});
    const loose_pieces crowd_pieces(crowded.path(""));
    {
        folder_budget crowd_budget;
        const auto before = counted::live_bytes();
        counted::reset_peak_bytes();
        const auto found = find_names(crowd_pieces.pieces(), *models, crowd_budget);
        CHECK(found.texts.size() == 4'000);
        CHECK(counted::peak_bytes() - before <= static_cast<std::ptrdiff_t>(crowd_budget.peak()));
        CHECK(counted::live_bytes() - before <= static_cast<std::ptrdiff_t>(crowd_budget.used()) + small_change);
    }
    // Walls that stand on floors outside their own building.
    const border_map border;
    const loose_pieces border_pieces(border.folder.path(""));
    const auto write_border = [&](folder_budget& budget) {
        return write_pages(border_pieces.pieces(), border.models, budget);
    };
    check_charges(write_border);
    check_limit(write_border);

    const loose_pieces cave("fixtures/map/format-10/cave");
    folder_buildings none(models_of("cave"));
    folder_budget held;
    const auto cave_names = find_names(cave.pieces(), none.assets(), held);
    const auto before = counted::live_bytes(), charged = static_cast<std::ptrdiff_t>(held.used());
    const khaoz::fp::FpScope scope;
    const page_sources sources(scope, cave.pieces(), cave_names, none, held);
    CHECK(counted::live_bytes() - before <= static_cast<std::ptrdiff_t>(held.used()) - charged + small_change);

    // It makes too many allocations to fail each of them, so the steps grow.
    for (std::size_t allowed = 0;; allowed += 1 + allowed / 16) {
        CAPTURE(allowed);
        counted::fail_allocation_after(allowed);
        const bool reported = tells_of_memory("pages", write, std::nullopt);
        const bool failed = !counted::allocation_failure_pending();
        counted::cancel_allocation_failure();
        REQUIRE(reported == failed);
        if (!failed)
            break;
    }
}

TEST_CASE("what buildings and models name outside of themselves charges what it takes") {
    const auto text = read_bytes("fixtures/map/folder-border.tsv");
    std::vector<std::string> rows;
    for (const auto line : split(text, '\n')) {
        rows.emplace_back(line);
        for (const std::string_view name : {"wall-far", "wall-long", "dock"}) {
            if (line.find(std::string(R"({"id":")").append(name).append("\"")) == std::string_view::npos)
                continue;
            // The strip of each building follows the chain of another one, and each deck stands on a floor far away.
            for (int n = 1'000; n < 1'040; ++n) {
                auto copy = std::string(line);
                for (const std::string_view old : {"wall-far", "wall-long", R"("id":"dock)"})
                    for (auto at = copy.find(old); at != std::string::npos; at = copy.find(old, at + 1))
                        copy.insert(at + old.size(), std::to_string(n) + std::string(2'000, 'x'));
                constexpr std::string_view number = R"("numericId":")";
                for (auto at = copy.find(number); at != std::string::npos; at = copy.find(number))
                    copy.replace(at, copy.find('"', at + number.size()) + 1 - at, R"("numericId":null)");
                rows.push_back(std::move(copy));
            }
        }
    }
    const std::vector<std::string_view> views(rows.begin(), rows.end());
    const map_copy folder("yard");
    write_rows(folder, views);
    const loose_pieces pieces(folder.path(""));
    const auto models = yard_models_with({{"assets/deck-support", deck_with_beam("raft")}});
    const auto write = [&](folder_budget& budget) { return write_pages(pieces.pieces(), models, budget); };
    check_charges(write);
    check_limit(write);

    folder_buildings buildings(models);
    folder_budget held;
    const auto names = find_names(pieces.pieces(), *models, held);
    const auto before = counted::live_bytes(), charged = static_cast<std::ptrdiff_t>(held.used());
    counted::reset_peak_bytes();
    const khaoz::fp::FpScope scope;
    const page_sources sources(scope, pieces.pieces(), names, buildings, held);
    CHECK(counted::live_bytes() - before <= static_cast<std::ptrdiff_t>(held.used()) - charged + small_change);
    CHECK(counted::peak_bytes() - before <= static_cast<std::ptrdiff_t>(held.peak()) - charged + small_change);

    // Each building alone, because the chains of all of them hide its names.
    const auto all = pieces.pieces();
    const row_form form(all.settings.members());
    for (const auto& square : all.squares) {
        const typed_rows<prefab_set_block> instances(form, square, thing_list::instance, held);
        for (std::size_t row = 0; row < square.of(thing_list::instance).size(); ++row) {
            const auto& building = instances->data().instances[row];
            if (building.removed)
                continue;
            CAPTURE(building.id);
            folder_budget one;
            const auto empty = counted::live_bytes();
            const auto parts = buildings.building(building, one);
            CHECK(counted::live_bytes() - empty <= static_cast<std::ptrdiff_t>(one.used()));
        }
    }
}

TEST_CASE("large files of a model charge what they take") {
    const auto manifest = read_bytes("fixtures/map/maps/yard/assets/manifest");
    // The name of a light file goes into the digest of the deck.
    const border_map border;
    const auto named = std::string("\"").append(16'384, 'g').append("\"");
    const auto long_name =
        yard_models_with({{"assets/manifest", changed_everywhere(manifest, {R"("glow-light")", named})}});
    border.write_all_pages(long_name);
    opened folder(border.folder);
    check_charges([&](folder_budget& budget) -> folder_answer<bool> {
        const auto failure = folder.map().check_models(*long_name, budget);
        return failure ? folder_answer<bool>(*failure) : folder_answer<bool>(true);
    });
}

TEST_CASE("a building charges the files of its models") {
    const auto models = yard_models_with({{"assets/deck-support", deck_of_patches(4'000)}});

    const loose_pieces pieces("fixtures/map/format-10/yard");
    const auto yard_pieces = pieces.pieces();
    const row_form form(yard_pieces.settings.members());
    folder_budget rows;
    const auto& square = *std::ranges::find(yard_pieces.squares, square_place{0, -1}, &square_pieces::place);
    const typed_rows<prefab_set_block> instances(form, square, thing_list::instance, rows);
    const auto check = [&](std::string_view id, prefab_bindings bindings, std::vector<prefab_override> changes) {
        CAPTURE(id);
        const auto& standing = *std::ranges::find(instances->data().instances, id, &prefab_instance::id);
        std::ranges::copy(standing.bindings.entries, std::back_inserter(bindings.entries));
        const prefab_instance changed{standing.id,
                                      standing.resource_id,
                                      standing.resource_sha256,
                                      standing.transform,
                                      standing.parent_space,
                                      std::move(bindings),
                                      std::move(changes),
                                      false,
                                      false};
        folder_buildings buildings(models);
        folder_budget budget;
        // What the first look leaves in the cache has its charge too.
        for (int look = 0; look < 2; ++look) {
            const auto before = counted::live_bytes();
            const auto used = budget.used();
            counted::reset_peak_bytes();
            const auto parts = buildings.building(changed, budget);
            CHECK(counted::peak_bytes() - before <= static_cast<std::ptrdiff_t>(budget.peak() - used));
            CHECK(counted::live_bytes() - before <= static_cast<std::ptrdiff_t>(budget.used() - used));
        }
    };
    check("b", {}, {});
    // The tower has no deck of its own, and an object in it becomes one.
    const auto brought = [] {
        return prefab_bindings{{{{"Light", "item/glow-light/glow"}, "glow", {}, false},
                                {{"Surface", "item/deck-support/floor"}, "floor", {}, false}}};
    };
    std::vector<prefab_override> other_model, other_object;
    other_model.push_back({{"Placement", "item"}, prefab_placement_override{{}, "deck", {}}});
    check("tower", brought(), std::move(other_model));
    for (const auto& child : models->find_prefab("hut")->children)
        if (child.key.key == "deck") {
            auto object = std::get<prefab_placement>(child.value);
            object.id = "item";
            const prefab_child_key key{"Placement", "item"};
            other_object.push_back(
                {key, prefab_replace_override{std::make_unique<const prefab_child>(
                          key, object, child.local_transform, child.references, child.payload_kind)}});
        }
    REQUIRE(other_object.size() == 1);
    check("tower", brought(), std::move(other_object));
}

TEST_CASE("a hash takes the same room for every text") {
    const khaoz::fp::FpScope scope;
    const auto check = [&](const std::function<void(form_writer&)>& body) {
        const auto before = counted::live_bytes();
        counted::reset_peak_bytes();
        const auto digest = hash_named_list(scope, "name", body);
        CHECK(counted::peak_bytes() - before <= static_cast<std::ptrdiff_t>(hash_room));
        CHECK(digest != khaoz::worlddata::digest256{});
    };
    const auto raw = std::string("\"").append(16'000, 'x').append("\"");
    const std::string quotes(16'000, '"');
    for (const std::size_t size : {std::size_t{8}, std::size_t{1'000}, raw.size()})
        check([&, size](form_writer& out) {
            out.array([&] {
                for (int n = 0; n < 200; ++n)
                    out.encoded(std::string_view(raw).substr(0, size));
            });
        });
    check([&](form_writer& out) { out.text(quotes); });
    check([&](form_writer& out) {
        std::vector<form_writer::member> members;
        members.reserve(canonical_member_limit);
        for (std::size_t n = 0; n < canonical_member_limit; ++n)
            members.push_back({std::string_view(raw).substr(1, 200), [&out, &quotes] { out.text(quotes); }});
        out.object(std::move(members));
    });
}

TEST_CASE("many rows and long rows of each list charge what they take") {
    const map_copy folder("yard");
    const auto border = read_bytes("fixtures/map/folder-border.tsv");
    const auto first = split(border, '\n').front();
    REQUIRE(first.starts_with("settings\t"));
    const auto mark = std::string(value_of(first.substr(first.find('\t') + 1), "numericIdHighWaterMark"));
    const auto settings = changed(std::string(first), {mark, R"("20000")"});
    const auto models = models_of("yard");
    const auto check = [&](const std::vector<std::string>& rows, std::optional<folder_fault> expected = std::nullopt) {
        std::vector<std::string_view> lines{settings};
        lines.insert(lines.end(), rows.begin(), rows.end());
        write_rows(folder, lines);
        CAPTURE(rows.front().substr(0, 80));
        const loose_pieces pieces(folder.path(""));
        check_charges([&](folder_budget& budget) { return write_pages(pieces.pieces(), models, budget); }, expected);
    };
    // Every # is the number of the row, and all numbers have as many digits.
    const auto many = [](std::string_view row, int count = 2'000) {
        std::vector<std::string> rows;
        rows.reserve(static_cast<std::size_t>(count));
        for (int n = 0; n < count; ++n)
            rows.push_back(changed_everywhere(std::string(row), {"#", std::to_string(10'000 + n)}));
        return rows;
    };
    const auto joined = [&](std::string_view item, int count) {
        std::string list;
        for (const auto& next : many(item, count))
            list.append(list.empty() ? "" : ",").append(next);
        return list;
    };
    const std::string west("thing\t-1\t-1\t"), home("thing\t0\t0\t");
    const std::string post =
        west + R"(placement	{"id":"post","kind":"item","x":-9,"z":-9,"y":0,"yaw":0,"scale":1,"tags":[]})";
    const std::string lamp = R"({"kind":"Light","key":"lamp#"},"worldId":"kept#","numericId":null,"removed":)";
    for (
        const std::string_view row : {
            R"(placement	{"id":"p#","kind":"item","x":-9,"z":-9,"y":0,"yaw":0,"scale":1,"tags":[],"numericId":"#","assetId":"item"})",
            R"(attachment	{"placementId":"p#","resourceId":"glow-light","resourceSha256":"bf31fed63e085cf0238c94528de5cd48d5a0b9014d0cab129ef155528dbe3713","kind":"Light","children":[],"retired":true})",
            R"(light	{"payloadVersion":1,"id":"l#","owner":null,"position":{"x":-9,"y":3,"z":-9},"colour":{"x":1,"y":1,"z":1},"intensity":1,"radius":60,"castShadows":true})",
            R"(marker	{"payloadVersion":1,"id":"m#","name":"n#","position":{"x":-9,"y":1,"z":-9},"yawRadians":0,"role":"gate","enabled":true,"tags":[]})",
            R"(spawn	{"id":"s#","archetypeId":"rat","x":-9,"z":-9,"enabled":true,"tags":[]})",
            R"(playerSpawn	{"id":"s#","x":-9,"z":-9,"yaw":0,"enabled":true,"tags":[]})",
            R"(roof	{"scope":"World","kind":"Placement","id":"p#"})",
            R"(roofLink	{"id":"l#","roof":{"scope":"World","kind":"Placement","id":"post"},"rooms":[],"groups":[],"aboveY":3})",
            R"(roofGroup	{"id":"g#","rooms":[]})",
            R"(storey	{"payloadVersion":1,"id":"s#","name":"Ground","instanceId":null})",
            R"(surface	{"id":"f#","frame":{"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"NegativeZ","datum":"WorldY0"},"role":"SupportFloor","presencePolicy":"Native"})",
            R"(water	{"id":"w#","surfaceY":0,"medium":"brine","renderMaterial":"blue","domain":{"frame":{"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"NegativeZ","datum":"WorldY0"},"rects":[{"minX":"-9","minZ":"2","maxX":"9","maxZ":"3"}],"rings":[]},"covers":[]})",
            R"(plantMask	{"layer":1,"id":"m#","owner":{"scope":"World","kind":"Placement","id":"post"},"support":{"kind":"Surface","surfaceId":"exterior"},"kind":"Solid","footprint":{"minX":-9,"minZ":-9,"maxX":-8,"maxZ":-8}})",
            R"(area	{"order":#,"name":"a#","shape":{"type":"disc","centerX":-2,"centerZ":-20,"radius":4},"tags":[]})",
        }) {
        CAPTURE(row);
        auto rows = many(west + std::string(row));
        // Attachments and roofs have an object each.
        if (row.starts_with("attachment") || row.starts_with("roof\t"))
            for (auto& object : many(changed(post, {R"("id":"post")", R"("id":"p#")"})))
                rows.push_back(std::move(object));
        rows.push_back(post);
        check(rows);
    }
    check(many(
        home +
        R"(transform	{"kind":"Light","ownerId":"o#","transform":{"x":2,"y":3,"z":-12,"yawRadians":0,"scale":1},"sourceDigest":"8228a042cc3b280ca279231bba9d05492424a1d5d6d10b27c6909fb3c1a6cd3d"})"));
    check(many(home + R"(transfer	{"instanceId":"gone","binding":{"child":)" + lamp + "false}}"));
    check(many(
        "patch\t0\t-1\t"
        R"({"key":{"surfaceId":"exterior","slotX":"#","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,"heights":"AAAAAAAAAAAAAAAAAAAAAA==","cells":"AAAAAAAAAAA=","presence":"AQAAAAAAAAA=","cornerDependencies":[],"edgeSubdivisions":[],"records":[]})"));

    // The largest patch that there is.
    const auto letters = [](std::size_t count, std::string_view end) { return std::string(count, 'A').append(end); };
    check(
        {"patch\t0\t-1\t"
         R"({"key":{"surfaceId":"hall-floor","slotX":"0","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":64,"depth":64,"heights":")" +
         letters(22'534, "==") + R"(","cells":")" + letters(43'691, "=") + R"(","presence":")" +
         std::string(682, '/').append("8=") + R"(","cornerDependencies":[],"edgeSubdivisions":[],"records":[]})"});

    // One row with a long name, whose letters are all escaped in the names of its children.
    const std::string slashes(16'000, '/');
    check({changed_everywhere(home + R"(transfer	{"instanceId":"gone","binding":{"child":)" +
                                  changed_everywhere(lamp, {"#", ""}) + "false}}",
                              {"gone", slashes})});
    check({west + R"(marker	{"payloadVersion":1,"id":"m","name":")" + slashes +
           R"(","position":{"x":-9,"y":1,"z":-9},"yawRadians":0,"role":"gate","enabled":true,"tags":[]})"});

    // One row with a long list.
    const auto tags = std::string("\"").append(16'000, 'x').append("\"");
    check({changed(post, {R"("tags":[])", "\"tags\":[" + tags + "," + tags + "," + tags + "]"})});
    check({changed(post, {R"("tags":[])", "\"tags\":[" + joined(R"("t#")", 4'000) + "]"})});
    check({west + R"(roofGroup	{"id":"far","rooms":[)" +
           joined(R"({"scope":"World","kind":"Record","id":"room#"})", 1'025) + "]}"},
          folder_fault::missing_target);
    check(
        {west +
         R"(instance	{"id":"gone","resourceId":"canopy","resourceSha256":"64981bc4db29d6364aadce85e8c64845b9141dcd210aee706d5bfa86bc671633","transform":{"position":{"x":-9,"y":0,"z":-9},"yawRadians":0,"scale":1},"bindings":{"entries":[)" +
         joined("{\"child\":" + lamp + "true}", 4'000) + R"(]},"overrides":[],"removed":true})"});
}

TEST_SUITE_END();
