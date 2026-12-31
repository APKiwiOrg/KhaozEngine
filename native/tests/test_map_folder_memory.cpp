#include "failing_allocations.hpp"
#include "map_folder_border.hpp"
#include "map_folder_copy.hpp"
#include "map_loose_pieces.hpp"
#include "map_made_world.hpp"

#include "worlddata/map/answer_errors.hpp"
#include "worlddata/map/folder_homes.hpp"
#include "worlddata/map/folder_page_sources.hpp"
#include "worlddata/map/folder_refusal.hpp"
#include "worlddata/map/folder_row_form.hpp"
#include "worlddata/map/folder_squares.hpp"
#include "worlddata/map/folder_writing.hpp"
#include "worlddata/map/map_folder.hpp"
#include "worlddata/map/prefab_set.hpp"
#include "worlddata/map/refusal_error.hpp"
#include "worlddata/map/root_digest.hpp"
#include "worlddata/map/scene_capture_checks.hpp"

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
/// Paths, handles and the strings that keep their few letters inside themselves.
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

/// Checks that a piece of work takes no more at any time than it charges, and keeps what it says.
template <typename Work> void check_charges(const Work& work, std::optional<folder_fault> expected = std::nullopt) {
    folder_budget budget;
    const auto before = counted::live_bytes();
    counted::reset_peak_bytes();
    const auto kept = work(budget);
    const auto peak = counted::peak_bytes() - before;
    CHECK(fault_of(kept) == expected);
    CHECK(peak <= static_cast<std::ptrdiff_t>(budget.peak()) + small_change);
    CHECK(std::abs(counted::live_bytes() - before - static_cast<std::ptrdiff_t>(budget.used())) <= small_change);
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

} // namespace

TEST_SUITE_BEGIN("map_folder_memory");

TEST_CASE("a map and its pages charge what they take") {
    check_charges([](folder_budget& budget) { return map_folder::open(yard, budget); });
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
    // Each patch is small, and each becomes a child of the building.
    const auto deck = read_bytes("fixtures/map/maps/yard/assets/deck-support");
    std::string patches("["), slots("[");
    for (int n = 0; n < 4'000; ++n) {
        const auto number = std::to_string(n);
        patches.append(n == 0 ? "" : ",").append(R"({"key":{"surfaceId":"floor","slotX":")").append(number);
        patches.append(R"(","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,"heights":")");
        patches.append(R"(AAAAAAAAAAAAAAAAAAAAAA==","cells":"AAAAAAAAAAA=","presence":"AQAAAAAAAAA=",)");
        patches.append(R"("cornerDependencies":[],"edgeSubdivisions":[],"records":[]})");
        slots.append(n == 0 ? "" : ",").append(R"({"path":"/patches/)").append(number);
        slots.append(R"(/key/surfaceId","target":{"scope":"Local","kind":"Surface","id":"floor"}})");
    }
    auto broad = changed(deck, {value_of(deck, "patches"), patches.append("]")});
    broad = changed(std::move(broad), {value_of(deck, "references"), slots.append("]")});
    const auto models = yard_models_with({{"assets/deck-support", broad}});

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

TEST_SUITE_END();
