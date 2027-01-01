#include "map_lone_masks.hpp"
#include "map_overgrown_yard.hpp"
#include "map_window_comparison.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstddef>
#include <memory>
#include <string>
#include <string_view>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

/// Both sides of x = 0 on the ledge, where plants grow.
constexpr ground_box ledge{-4, -4, 4, 0};

struct both_plants {
    grown_plants nine;
    grown_plants ten;
};

/// The plants of the ledge in both formats, which have to be the same.
both_plants plants_on_ledge(const planted_yard& yard) {
    const map_trace::scratch_folder place;
    const both_formats map(yard.text(), place.path, models_of("yard"));
    const auto scope = scope_of(ledge, scene_channels::all);
    return {plants_of(*map.map, map.nine, scope), plants_of(scene_manifest{}, map.ten(), scope)};
}

void check_same(const both_plants& found) {
    CHECK(difference(found.nine.plants, found.ten.plants) == "");
    CHECK(difference(found.nine.needs, found.ten.needs) == "");
}

bool has(const grown_plants& plants, std::string_view need) {
    return std::ranges::any_of(plants.needs, [&](const std::string& row) { return row.starts_with(need); });
}

std::size_t free_ledge() {
    const auto found = plants_on_ledge(planted_yard().solid_objects(false));
    check_same(found);
    CHECK(found.nine.complete == found.nine.chunks);
    CHECK(found.nine.grown > 100);
    return found.nine.grown;
}

} // namespace

TEST_SUITE_BEGIN("map_folder_clearing");

TEST_CASE("plants keep away from a mask of a floor, of the whole map or of one square") {
    const auto all = free_ledge();
    for (const std::string_view floor : {"exterior", "ledge"}) {
        CAPTURE(floor);
        planted_yard yard;
        yard.masks({{"patch", "Surface", floor, "ledge", "Solid", "-3,-3", "3,-1"}})
            .grounds({{"Surface", floor, "ledge"}});
        const auto found = plants_on_ledge(yard);
        check_same(found);
        CHECK(has(found.ten, "owner Surface " + std::string(floor)));
        CHECK(found.ten.complete == found.ten.chunks);
        CHECK(found.ten.grown < all);
        CHECK(found.ten.grown > 0);
        // The same mask with clearing switched off.
        const auto off = plants_on_ledge(yard.solid_objects(false));
        check_same(off);
        CHECK(off.ten.grown == all);
    }
}

TEST_CASE("plants keep away from a mask and from a rule that is larger than the model, also in the next square") {
    const auto all = free_ledge();
    // The object stands in the west square, and what it keeps away reaches over the border to the east.
    for (const bool by_rule : {false, true}) {
        CAPTURE(by_rule);
        planted_yard yard;
        yard.grounds({{"Placement", "post", "ledge"}});
        if (by_rule)
            yard.rules({{"wide", "item", "first", "Solid", "-1,-1", "5,1"}});
        else
            yard.masks({{"wide", "Placement", "post", "ledge", "Solid", "-1,-1", "5,1"}});
        const auto found = plants_on_ledge(yard);
        check_same(found);
        CHECK(has(found.ten, "owner Placement post"));
        CHECK(found.ten.complete == found.ten.chunks);
        CHECK(found.ten.grown < all);
        CHECK(found.ten.grown > 0);
        const auto off = plants_on_ledge(yard.solid_objects(false));
        check_same(off);
        CHECK(off.ten.grown == all);
    }
}

TEST_CASE("the seat of a floor is looked up where the map begins, and without ground there nothing grows") {
    const auto all = free_ledge();
    for (const std::string_view ground : {"ledge", "cave-floor"}) {
        CAPTURE(ground);
        planted_yard yard;
        yard.masks({{"patch", "Surface", "exterior", "ledge", "Solid", "-3,-3", "3,-1"}})
            .grounds({{"Surface", "exterior", ground}});
        const auto found = plants_on_ledge(yard);
        check_same(found);
        CHECK(has(found.ten, "seat 0 0 -0x1p+1 -0x1p+1"));
        // No floor of the cave is under that place.
        CHECK((found.ten.complete == found.ten.chunks) == (ground == "ledge"));
        const auto off = plants_on_ledge(yard.solid_objects(false));
        check_same(off);
        CHECK(off.ten.grown == all);
    }
}

TEST_CASE("every window of a yard in which all kinds of things keep plants away is that of format 9") {
    const map_trace::scratch_folder place;
    const both_formats map(overgrown_yard(), place.path, models_of("yard"));
    tally counts;
    compare_map(map, counts, 7);
    MESSAGE(counts.windows << " windows with " << counts.held_text());
    CHECK(counts.held.at(static_cast<std::size_t>(compared::plant)) > 0);
}

TEST_CASE("plants between two masks of a floor of the whole map do not ask for its ground") {
    const auto all = free_ledge();
    // One mask lies far in the west and one far in the east of the ledge, and format 9 takes one box around both.
    for (const std::string_view ground : {"ledge", "cave-floor"}) {
        CAPTURE(ground);
        planted_yard yard;
        yard.masks({{"east", "Surface", "exterior", "ledge", "Solid", "30,-3", "31,-2"},
                    {"west", "Surface", "exterior", "ledge", "Solid", "-31,-3", "-30,-2"}})
            .grounds({{"Surface", "exterior", ground}});
        const auto found = plants_on_ledge(yard);
        CHECK(has(found.nine, "owner Surface exterior"));
        CHECK_FALSE(has(found.ten, "owner Surface exterior"));
        CHECK(found.ten.complete == found.ten.chunks);
        CHECK(found.ten.grown == all);
        // Also without ground at that seat nothing is missing in the gap. Only what the window needs is different.
        CHECK(difference(found.nine.plants, found.ten.plants) == "");
    }
    // The masks of an object still count as one box, also when they stand in two layers.
    planted_yard yard;
    yard.masks({{"east", "Placement", "post", "ledge", "Solid", "30,-3", "31,-2"},
                {"west", "Placement", "post", "ledge", "Solid", "-31,-3", "-30,-2"}})
        .grounds({{"Placement", "post", "ledge"}});
    const auto found = plants_on_ledge(yard);
    check_same(found);
    CHECK(has(found.ten, "owner Placement post"));
}

TEST_CASE("a window that touches one of several masks of a floor of the whole map has the plants of format 9") {
    const auto all = free_ledge();
    planted_yard yard;
    yard.masks({{"here", "Surface", "exterior", "ledge", "Solid", "-3,-3", "3,-1"},
                {"west", "Surface", "exterior", "cave-floor", "Solid", "-31,-3", "-30,-2"}})
        .grounds({{"Surface", "exterior", "ledge"}});
    const auto found = plants_on_ledge(yard);
    CHECK(difference(found.nine.plants, found.ten.plants) == "");
    CHECK(found.ten.complete == found.ten.chunks);
    CHECK(found.ten.grown < all);
    CHECK(found.ten.grown > 0);
    // Format 9 also asks for the floor under the mask that lies elsewhere.
    CHECK(has(found.nine, "owner Surface cave-floor"));
    CHECK_FALSE(has(found.ten, "owner Surface cave-floor"));
}

TEST_SUITE_END();
