#include "failing_allocations.hpp"
#include "map_folder_copy.hpp"
#include "map_made_world.hpp"

#include "worlddata/map/map_folder.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <filesystem>
#include <optional>
#include <stdexcept>
#include <string>
#include <string_view>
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

/// Takes a page out of its answer. A copy would keep views of the bytes of the other one.
template <typename Value> Value take_page(folder_answer<std::optional<Value>> answer) {
    static_cast<void>(read_page(answer));
    auto* found = std::get_if<std::optional<Value>>(&answer);
    return found == nullptr ? Value{} : std::move(*found).value_or(Value{});
}

template <typename Value> std::optional<folder_fault> fault_of(const folder_answer<Value>& answer) {
    const auto* failure = std::get_if<folder_failure>(&answer);
    return failure == nullptr ? std::nullopt : std::optional(failure->fault);
}

/// Checks that a piece of work takes no more at any time than it charges, and keeps what it says.
template <typename Work> void check_charges(const Work& work) {
    folder_budget budget;
    const auto before = counted::live_bytes();
    counted::reset_peak_bytes();
    const auto kept = work(budget);
    const auto peak = counted::peak_bytes() - before;
    CHECK_FALSE(fault_of(kept).has_value());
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

/// The settings of the yard with many floors that say nothing but their name.
std::string many_floors(const map_copy& copy, std::size_t count) {
    const auto line = canonical_line(copy.read("map.json"));
    const auto floors = value_of(line, "surfaces");
    std::string many("[");
    for (std::size_t at = 0; at < count; ++at)
        many.append(at == 0 ? "" : ",").append(R"({"id":"f)").append(std::to_string(at)).append("\"}");
    return indented_form(changed(line, {floors, many.append("]")}));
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
    copy.save("map.json", many_floors(copy, 60'000));
    const auto place = copy.place();
    check_charges([&](folder_budget& budget) { return map_folder::open(place, budget); });
    check_limit([&](folder_budget& budget) { return map_folder::open(place, budget); });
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

        // Four squares on the corner of four regions, with all pages and pieces that they need.
        const auto charged = static_cast<std::int64_t>(budget.used());
        std::vector<region_page> regions;
        std::vector<reach_page> reaches;
        std::vector<folder_bytes> pieces;
        for (const square_place region : {square_place{0, 0}, {1, 0}, {0, 1}, {1, 1}}) {
            regions.push_back(take_page(map.region(region, budget)));
            reaches.push_back(take_page(map.reach(region, budget)));
        }
        for (const square_place square : {square_place{7, 7}, {8, 7}, {7, 8}, {8, 8}}) {
            const auto& page = regions[(square.z == 8 ? 2U : 0U) + (square.x == 8 ? 1U : 0U)];
            const auto* entry = page.square(square);
            REQUIRE(entry != nullptr);
            auto piece = map.read({folder_kind::things, square}, entry->things.value_or(file_ref{}), budget);
            REQUIRE(std::holds_alternative<folder_bytes>(piece));
            pieces.push_back(std::get<folder_bytes>(std::move(piece)));
        }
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
    CHECK(small.window.reads.files == 12);
    for (const auto& other : {large, sparse}) {
        // Beside one row for each region on the start page nothing is larger.
        CHECK(other.opening == small.opening);
        CHECK(other.window == small.window);
    }
}

TEST_CASE("a map reports every failed allocation") {
    const auto ran_out = [](const auto& answer) {
        const auto fault = fault_of(answer);
        REQUIRE((!fault || fault == folder_fault::out_of_memory));
        return fault.has_value();
    };
    counted::fail_each_allocation([] {},
                                  [&] {
                                      folder_budget budget;
                                      return ran_out(map_folder::open(yard, budget));
                                  });
    folder_budget first;
    const auto opened = map_folder::open(yard, first);
    REQUIRE(std::holds_alternative<map_folder>(opened));
    const auto& map = std::get<map_folder>(opened);
    counted::fail_each_allocation([] {},
                                  [&] {
                                      folder_budget budget;
                                      return ran_out(map.region({0, -1}, budget));
                                  });
    counted::fail_each_allocation([] {},
                                  [&] {
                                      folder_budget budget;
                                      return ran_out(map.reach({0, 0}, budget));
                                  });
    counted::fail_each_allocation([] {},
                                  [&] {
                                      folder_budget budget;
                                      return ran_out(map.models(budget));
                                  });
}

TEST_SUITE_END();
