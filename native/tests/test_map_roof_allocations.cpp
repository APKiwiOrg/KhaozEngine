#include "counted_allocations.hpp"
#include "map_allocation_sweep.hpp"
#include "map_prepared_roof_fixture.hpp"
#include "map_room_growth_scene.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/membership_byte_sizes.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstddef>
#include <memory>
#include <string>
#include <vector>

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

    TEST_CASE("a large header index is refused before allocating its rows") {
        namespace map = khaoz::worlddata::map;
        namespace counted = khaoz::test;
        constexpr std::size_t groups_count = 8192;
        std::vector<std::string> names;
        std::vector<map::prefab_roof_group> groups;
        names.reserve(groups_count);
        groups.reserve(groups_count);
        for (std::size_t i = 0; i < groups_count; ++i) {
            const auto& id = names.emplace_back(std::to_string(i));
            groups.push_back({id, {}});
        }
        map::map_effective_view view{};
        view.witness.complete = true;
        constexpr std::size_t allowance = 65536;
        const map::roof_scene scene{view, {{}, groups, {}}, {allowance, 262144}, true, false};
        const auto initial = counted::live_bytes();
        counted::reset_peak_bytes();
        const auto result = map::roof_evaluation_buffer::prepare(scene);
        const auto peak = counted::peak_bytes() - initial;
        REQUIRE(result.capacity);
        CHECK(result.status() == map::roof_prepare_status::capacity_exceeded);
        CHECK(map::filled(result.capacity).limit == map::roof_capacity_limit::prepared_bytes);
        CHECK(map::filled(result.capacity).demand == 262144);
        CHECK(map::filled(result.capacity).allowance == allowance);
        CHECK(peak < static_cast<std::ptrdiff_t>(allowance));
    }

    TEST_CASE("a refused complete policy leaves the same room ready for a clean preparation") {
        namespace map = khaoz::worlddata::map;
        const auto make = [] { return std::make_unique<map_space_tests::prepared_roof_fixture>(6); };
        const auto ask = [](const auto& fixture) {
            return map::roof_evaluation_buffer::prepare({fixture.spaces.view, fixture.intent(), {}, true, false}, true);
        };
        const auto read = [](const map::roof_prepare_result& result) {
            return map_space_tests::swept(result, result.buffer ? "prepared" : "empty");
        };
        const auto control = make();
        REQUIRE(ask(*control).buffer);
        map_space_tests::sweep_allocations(make, ask, read);
    }

    TEST_CASE("a growing scene takes no more memory than it counts") {
        namespace map = khaoz::worlddata::map;
        namespace counted = khaoz::test;
        if (!map::membership_byte_sizes::release_container_layout)
            return;
        std::ptrdiff_t smaller_peak = 0, smaller_limit = 0, smaller_kept = 0, smaller_count = 0;
        bool grown = false;
        for (const auto& row : map_space_tests::room_growth_rows()) {
            CAPTURE(row.thing);
            CAPTURE(row.count);
            const map_space_tests::room_growth_scene growing(row.thing, row.count);
            auto scene = growing.scene();
            scene.limits.prepared_bytes = row.native;
            const auto initial = counted::live_bytes();
            counted::reset_peak_bytes();
            const auto result = map::roof_evaluation_buffer::prepare(scene);
            const auto taken = counted::peak_bytes() - initial;
            const auto kept = counted::live_bytes() - initial;
            REQUIRE(result.buffer);
            REQUIRE(result.counts);
            const auto allowed = static_cast<std::ptrdiff_t>(row.native);
            const auto charged = static_cast<std::ptrdiff_t>(map::filled(result.counts).retained_bytes);
            CHECK(taken <= allowed);
            CHECK(kept <= charged);
            if (grown) {
                const auto retained_growth = charged - smaller_count;
                CHECK(kept - smaller_kept <= retained_growth);
                // The minimum can be set by compiler scratch even when the final bounds grow faster.
                CHECK(taken - smaller_peak <= std::max(allowed - smaller_limit, retained_growth));
            }
            smaller_peak = taken;
            smaller_limit = allowed;
            smaller_kept = kept;
            smaller_count = charged;
            grown = !grown;
        }
    }
}
