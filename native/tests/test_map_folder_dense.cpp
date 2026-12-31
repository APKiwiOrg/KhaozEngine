#include "map_dense_world.hpp"
#include "map_folder_checks.hpp"

#include "worlddata/map/folder_numbers.hpp"
#include "worlddata/map/folder_squares.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <filesystem>
#include <string>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

/// A dense world of 60 squares in two regions, open for reading.
struct small_world {
    static constexpr dense_size size{10, 6, 200};
    map_trace::scratch_folder folder;
    dense_world made{folder.path / "map", size};
    opened map{text_of(folder.path / "map")};

  private:
    static std::string text_of(const std::filesystem::path& path) {
        const auto text = path.u8string();
        return {text.begin(), text.end()};
    }
};

} // namespace

TEST_SUITE_BEGIN("map_folder_dense");

TEST_CASE("a dense world opens by two files, and a window reads only what stands in it or reaches into it") {
    constexpr square_window window{{0, 0}, {6, 5}};
    const small_world world;
    const auto& map = world.map.map();
    CHECK(map.reads().files == 2);
    folder_budget budget;
    folder_squares squares(map, budget);
    REQUIRE_FALSE(squares.load(window).has_value());
    for (auto z = window.first.z; z <= window.last.z; ++z)
        for (auto x = window.first.x; x <= window.last.x; ++x) {
            const auto* square = squares.find({x, z});
            REQUIRE(square != nullptr);
            CHECK((square->things ? square->things->of(thing_list::placement).size() : 0) == 200);
            CHECK((square->ground ? square->ground->patches.size() : 0) == 4);
        }
    // The column beside the window reaches into it, and the next one does not.
    CHECK(squares.state({7, 0}) == square_state::loaded);
    CHECK(squares.state({8, 0}) == square_state::not_loaded);
    CHECK(squares.region({1, 0}) == nullptr);

    // At the border of two regions the square of the other one comes too.
    folder_squares border(map, budget);
    REQUIRE_FALSE(border.load(square_window{{7, 2}, {7, 2}}).has_value());
    CHECK(border.state({8, 2}) == square_state::loaded);
    CHECK(border.state({9, 2}) == square_state::not_loaded);
}

TEST_CASE("a name and a number of a dense world are found among many pages") {
    const small_world world;
    const auto& map = world.map.map();
    CHECK(map.start().ids.size() > 4);
    folder_budget budget;
    for (std::int32_t z = 0; z < small_world::size.squares_z; ++z)
        for (std::int32_t x = 0; x < small_world::size.squares_x; ++x)
            for (const std::int32_t n : {1, small_world::size.objects}) {
                const square_place square{x, z};
                CAPTURE(x);
                CAPTURE(z);
                CAPTURE(n);
                const auto homes = map.find_name(dense_world::object_id(square, n), budget);
                REQUIRE(std::holds_alternative<std::vector<name_home>>(homes));
                CHECK(std::get<std::vector<name_home>>(homes) ==
                      std::vector<name_home>{{square, thing_kind::placement, false}});
                const auto number = number_of({square, n}).value_or(0);
                const auto page = map.numbers_with(number, budget);
                const auto* entry = given(page).find(number);
                REQUIRE(entry != nullptr);
                CHECK(entry->square == square);
            }
}

TEST_SUITE_END();
