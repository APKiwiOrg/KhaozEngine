#include "counted_allocations.hpp"
#include "map_prepared_roof_fixture.hpp"
#include "worlddata/map/filled.hpp"

#include <doctest/doctest.h>

TEST_SUITE("map_roof_allocations") {

    TEST_CASE("the first and subsequent answers use only caller scratch") {
        namespace map = khaoz::worlddata::map;
        map_space_tests::prepared_roof_fixture fixture(6);
        fixture.spaces.view.scope.minimum = {-1e6F, -1e6F};
        fixture.spaces.view.scope.maximum = {1e6F, 1e6F};
        const map::roof_scene scene{fixture.spaces.view, fixture.intent(), {}, true, false};
        const auto ready = map::roof_evaluation_buffer::prepare(scene);
        REQUIRE(ready.buffer);
        const auto& buffer = map::filled(ready.buffer);
        map::roof_evaluation_scratch scratch(buffer);
        const auto points = fixture.points();
        const auto before = khaoz::test::scalar_allocations();
        const auto hidden = buffer.evaluate(points[0], map::roof_mode::automatic, scratch);
        const auto colour = !hidden.rows.empty() && hidden.rows.back().colour_visible;
        const auto outside = buffer.evaluate(points[4], map::roof_mode::automatic, scratch);
        const auto visible = !outside.rows.empty() && outside.rows.back().colour_visible;
        const auto after = khaoz::test::scalar_allocations();
        REQUIRE_FALSE(hidden.rows.empty());
        CHECK(hidden.status == map::membership_status::resolved);
        CHECK_FALSE(colour);
        CHECK(outside.status == map::membership_status::outside);
        CHECK(visible);
        CHECK(before == after);
    }
}
