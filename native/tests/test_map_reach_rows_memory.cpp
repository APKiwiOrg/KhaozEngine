#include "failing_allocations.hpp"
#include "map_folder_charge_watch.hpp"
#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_library.hpp"
#include "worlddata/map/reach_rows.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <new>
#include <optional>
#include <ostream>
#include <span>
#include <utility>
#include <variant>

namespace {

namespace counted = khaoz::test;
using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

constexpr square_place lamp_region{0, -1};
constexpr std::array lamp_squares{square_place{2, -1}, square_place{1, -1}, square_place{0, -1}, square_place{1, -1}};

template <typename Value> Value take(folder_answer<Value>&& answer) {
    REQUIRE(std::holds_alternative<Value>(answer));
    return std::get<Value>(std::move(answer));
}

struct window_answer {
    std::optional<folder_fault> fault;
    folder_file file{};
    std::optional<file_ref> expected;
    std::optional<std::uint64_t> line;
    std::uint64_t kept = 0;

    bool operator==(const window_answer&) const = default;
};

window_answer try_window(const square_store& store, const opened_folder& map, std::uint64_t limit) {
    constexpr folder_file file{folder_kind::reach, lamp_region};
    folder_budget budget(limit);
    auto read = store.reach(map, lamp_region, budget);
    if (const auto* failure = std::get_if<folder_failure>(&read))
        return {failure->fault, failure->file, failure->expected, failure->line};
    auto& page = std::get<held_piece<reach_page>>(read);
    const auto read_bytes = budget.used();
    try {
        const auto kept = retained_reach_rows::keep(page, lamp_squares, budget);
        return {{}, {}, {}, {}, budget.used()};
    } catch (const budget_exceeded&) {
        CHECK(page);
        CHECK(budget.used() == read_bytes);
        const auto* region = map.map().start().region(lamp_region);
        REQUIRE(region != nullptr);
        return {folder_fault::over_budget, file, region->reach, {}};
    }
}

} // namespace

TEST_SUITE_BEGIN("map_reach_rows_memory");

TEST_CASE("kept reach rows pay for their allocations while the whole page is still charged") {
    folder_library library("fixtures/map/format-10/lamp", models_of("lamp"));
    folder_budget open_budget;
    const auto map = take(library.open(open_budget));
    const auto& store = library.squares();
    folder_budget budget;
    const auto before = counted::live_bytes();
    {
        auto page = take(store.reach(*map, lamp_region, budget));
        const auto page_charge = budget.used();
        const auto before_keep = counted::live_bytes();
        counted::reset_peak_bytes();
        std::ptrdiff_t uncharged = 0;
        const auto kept = [&] {
            const charge_watch watch(budget);
            auto result = retained_reach_rows::keep(page, lamp_squares, budget);
            uncharged = watch.uncharged();
            return result;
        }();
        const auto peak_increment = counted::peak_bytes() - before_keep;
        const auto retained = counted::live_bytes() - before;
        CHECK(uncharged == 0);
        REQUIRE(kept);
        CHECK_FALSE(page);
        CHECK(budget.used() == kept.kept());
        CHECK(retained > 0);
        CHECK(retained <= static_cast<std::ptrdiff_t>(budget.used()));
        CHECK(peak_increment == retained);
        CHECK(budget.peak() >= page_charge + static_cast<std::uint64_t>(peak_increment));
    }
    CHECK(budget.used() == 0);
    CHECK(counted::live_bytes() == before);
}

TEST_CASE("the same reach budget opens alone and beside a window holding the page") {
    folder_library library("fixtures/map/format-10/lamp", models_of("lamp"));
    folder_budget open_budget;
    const auto map = take(library.open(open_budget));
    const auto& store = library.squares();

    std::uint64_t reading_need = 0, both_need = 0, kept_need = 0;
    {
        folder_budget budget;
        auto page = take(store.reach(*map, lamp_region, budget));
        reading_need = budget.peak();
        const auto whole = budget.used();
        const auto kept = retained_reach_rows::keep(page, lamp_squares, budget);
        kept_need = kept.kept();
        both_need = whole + kept_need;
    }
    REQUIRE(both_need > reading_need);
    for (const auto limit :
         {reading_need - 1, reading_need, reading_need + 1, both_need - 1, both_need, both_need + 1}) {
        CAPTURE(limit);
        const auto alone = try_window(store, *map, limit);
        folder_budget neighbour_budget;
        const auto neighbour = take(store.reach(*map, lamp_region, neighbour_budget));
        REQUIRE(neighbour);
        const auto beside = try_window(store, *map, limit);
        CHECK(alone == beside);
        if (limit < both_need) {
            CHECK(alone.fault == folder_fault::over_budget);
            CHECK(alone.file == folder_file{folder_kind::reach, lamp_region});
        } else {
            CHECK_FALSE(alone.fault.has_value());
            CHECK(alone.kept == kept_need);
        }
    }
}

TEST_CASE("a failed allocation leaves the reach page usable and returns the new charge") {
    folder_library library("fixtures/map/format-10/lamp", models_of("lamp"));
    folder_budget open_budget;
    const auto map = take(library.open(open_budget));
    const auto& store = library.squares();
    folder_budget budget;
    auto page = take(store.reach(*map, lamp_region, budget));
    const auto before = counted::live_bytes();
    const auto old_charge = budget.used();
    held_piece<retained_reach_rows> kept;
    counted::fail_each_allocation([] {},
                                  [&] {
                                      try {
                                          kept = retained_reach_rows::keep(page, lamp_squares, budget);
                                          return false;
                                      } catch (const std::bad_alloc&) {
                                          REQUIRE(page);
                                          CHECK_FALSE(page->backs_of({1, -1}).empty());
                                          CHECK(budget.used() == old_charge);
                                          CHECK(counted::live_bytes() == before);
                                          return true;
                                      }
                                  });
    REQUIRE(kept);
    CHECK_FALSE(page);
    kept = {};
    CHECK(budget.used() == 0);
    CHECK(store.counts().pieces == 0);
}

TEST_CASE("a region with no reach page distinguishes a read empty square from an unread square") {
    folder_budget budget;
    held_piece<reach_page> no_page;
    const auto kept = retained_reach_rows::keep(no_page, lamp_squares, budget);
    REQUIRE(kept);
    const auto rows = kept->at({1, -1});
    REQUIRE(rows.has_value());
    const auto empty = rows.value_or(reached_square_rows{});
    CHECK(empty.things.empty());
    CHECK(empty.names.empty());
    CHECK(empty.plants.empty());
    CHECK(empty.backs.empty());
    CHECK_FALSE(kept->at({3, -1}).has_value());
    CHECK_FALSE(kept->at({1, 7}).has_value());
}

TEST_SUITE_END();
