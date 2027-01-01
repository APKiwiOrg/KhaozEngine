#include "failing_allocations.hpp"
#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_library.hpp"
#include "worlddata/map/folder_squares.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

namespace counted = khaoz::test;
using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

constexpr std::string_view yard = "fixtures/map/format-10/yard";
/// What nobody charges: the path of a file and the members of a single row.
constexpr std::ptrdiff_t small_change = 4096;

template <typename Value> std::optional<folder_fault> fault_of(const folder_answer<Value>& answer) {
    const auto* failure = std::get_if<folder_failure>(&answer);
    return failure == nullptr ? std::nullopt : std::optional(failure->fault);
}

template <typename Content> const held_piece<Content>& given(const folder_answer<held_piece<Content>>& answer) {
    REQUIRE(std::holds_alternative<held_piece<Content>>(answer));
    return std::get<held_piece<Content>>(answer);
}

/// Checks that something shared takes no more than its first window pays, while it is read and afterwards. Gives what
/// the window pays too much for what stays.
template <typename Work> std::ptrdiff_t check_cost(const Work& work) {
    folder_budget budget;
    const auto before = counted::live_bytes();
    counted::reset_peak_bytes();
    const auto kept = work(budget);
    const auto peak = counted::peak_bytes() - before, left = counted::live_bytes() - before;
    REQUIRE_FALSE(fault_of(kept).has_value());
    CHECK(peak <= static_cast<std::ptrdiff_t>(budget.peak()) + small_change);
    CHECK(left <= static_cast<std::ptrdiff_t>(budget.used()) + small_change);
    return static_cast<std::ptrdiff_t>(budget.used()) - left;
}

/// Reads the map and every file of one region into a window, and gives the first fault.
std::optional<folder_fault> read_region(folder_library& library, folder_budget& budget) {
    const auto opened = library.open(budget);
    if (const auto fault = fault_of(opened))
        return fault;
    const auto& map = std::get<held_piece<opened_folder>>(opened);
    const auto& store = library.squares();
    const auto reach = store.reach(*map, {0, -1}, budget);
    if (const auto fault = fault_of(reach))
        return fault;
    const auto region = store.region(*map, {0, -1}, budget);
    if (const auto fault = fault_of(region))
        return fault;
    for (const auto& square : std::get<held_piece<region_page>>(region)->squares) {
        if (const auto fault = fault_of(store.things(*map, square, budget)))
            return fault;
        if (const auto fault = fault_of(store.ground(*map, square, budget)))
            return fault;
    }
    return map->superseded(budget).has_value() ? std::optional(folder_fault::newer_revision) : std::nullopt;
}

} // namespace

TEST_SUITE_BEGIN("map_folder_library_memory");

TEST_CASE("a shared map and its pieces take no more than a window pays for them") {
    folder_library library(std::string(yard), models_of("yard"));
    // A window pays for the values of map.json by the length of their text, which is far more than they take.
    static_cast<void>(check_cost([&](folder_budget& budget) { return library.open(budget); }));

    folder_budget budget;
    const auto opened = library.open(budget);
    const auto& map = *given(opened);
    const auto& store = library.squares();
    for (const auto& entry : map.map().start().regions) {
        CHECK(check_cost([&](folder_budget& own) { return store.reach(map, entry.place, own); }) <= small_change);
        CHECK(check_cost([&](folder_budget& own) { return store.region(map, entry.place, own); }) <= small_change);
        const auto region = store.region(map, entry.place, budget);
        for (const auto& square : given(region)->squares) {
            CHECK(check_cost([&](folder_budget& own) { return store.things(map, square, own); }) <= small_change);
            CHECK(check_cost([&](folder_budget& own) { return store.ground(map, square, own); }) <= small_change);
        }
    }
}

TEST_CASE("a window that finds no memory says so and leaves nothing in the store") {
    const auto models = models_of("yard");
    for (std::size_t allowed = 0;; allowed += 1 + allowed / 64) {
        CAPTURE(allowed);
        folder_library library(std::string(yard), models);
        folder_budget budget;
        counted::fail_allocation_after(allowed);
        const auto fault = read_region(library, budget);
        const bool failed = !counted::allocation_failure_pending();
        counted::cancel_allocation_failure();
        CHECK(budget.used() == 0);
        CHECK(library.squares().counts().pieces == 0);
        CHECK(library.squares().counts().bytes == 0);
        if (!failed) {
            CHECK_FALSE(fault.has_value());
            return;
        }
        CHECK(fault == folder_fault::out_of_memory);
        CHECK_FALSE(read_region(library, budget).has_value());
    }
}

TEST_CASE("an allocation failure leaves a shared square unpublished and another window can read it") {
    constexpr square_place place{-1, -1};
    folder_library library("fixtures/map/format-10/river", models_of("river"));
    folder_budget open_budget;
    const auto opened = library.open(open_budget);
    const auto& map = *given(opened);
    const auto& store = library.squares();
    folder_budget direct_budget;
    folder_squares direct(map.map(), direct_budget);
    REQUIRE_FALSE(direct.load(place).has_value());
    const auto* expected = direct.find(place);
    REQUIRE(expected != nullptr);
    REQUIRE(expected->things);
    REQUIRE(expected->ground);

    folder_budget failing_budget;
    std::unique_ptr<folder_squares> first;
    counted::fail_each_allocation([&] { first = std::make_unique<folder_squares>(map, store, failing_budget); },
                                  [&] {
                                      const auto failure = first->load(place);
                                      if (!failure)
                                          return false;
                                      CHECK(failure->fault == folder_fault::out_of_memory);
                                      CHECK(first->find(place) == nullptr);
                                      folder_budget peer_budget;
                                      folder_squares other(map, store, peer_budget);
                                      REQUIRE_FALSE(other.load(place).has_value());
                                      const auto* square = other.find(place);
                                      REQUIRE(square != nullptr);
                                      REQUIRE(square->things);
                                      REQUIRE(square->ground);
                                      CHECK(square->things->file.text() == expected->things->file.text());
                                      CHECK(square->ground->file.text() == expected->ground->file.text());
                                      return true;
                                  });
    const auto* complete = first->find(place);
    REQUIRE(complete != nullptr);
    CHECK(complete->state == square_state::loaded);
    first.reset();
    CHECK(failing_budget.used() == 0);
    CHECK(store.counts().pieces == 0);
}

TEST_SUITE_END();
