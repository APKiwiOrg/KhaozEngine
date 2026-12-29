#include "failing_allocations.hpp"
#include "map_placement_trace_scene.hpp"
#include "worlddata/map/placement_window.hpp"

#include <doctest/doctest.h>

#include <optional>
#include <ostream>

TEST_CASE("interrupted placement row preparation leaves the acquired window reusable" *
          doctest::test_suite("map_placement_window_allocations")) {
    namespace map = khaoz::worlddata::map;
    const auto source =
        map_placement_trace::capture("fixtures/map/maps/cave/whole.json", map_placement_trace::full_window(), "cave");
    std::optional<map::scene_acquisition_admission> admission;
    admission.emplace(source.window.scene->limits());
    const auto run = [&] { return map::prepare_placement_window(*source.document, source.window, {}, &*admission); };
    const auto control = run();
    REQUIRE(control.product);
    REQUIRE(control.product->rows.size() == 1);
    const auto expected = control.product->rows.front().stamp;
    const auto clean = [&] {
        admission.emplace(source.window.scene->limits());
        const auto result = run();
        REQUIRE(result.product);
        REQUIRE(result.product->rows.size() == 1);
        CHECK(result.product->rows.front().stamp == expected);
    };
    khaoz::test::fail_each_allocation(clean, [&] {
        const auto result = run();
        if (result.status == map::scoped_scene_status::out_of_memory) {
            CHECK_FALSE(result.product);
            CHECK(admission->counts().retained_bytes == 0);
            CHECK(admission->counts().transient_bytes == 0);
            return true;
        }
        REQUIRE(result.product);
        return false;
    });
}
