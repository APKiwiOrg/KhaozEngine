#include "map_room_growth_scene.hpp"
#include "worlddata/map/water_occupied.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <ostream>

namespace {

using namespace khaoz::worlddata::map;

} // namespace

TEST_CASE("occupied water checks the fixed room ceiling independently of record reads" *
          doctest::test_suite("map_water_occupied")) {
    const khaoz::fp::FpScope fp;
    exact_value minus_one;
    exact_value one;
    REQUIRE(exact_value::make(-1, 1, minus_one) == exact_status::ok);
    REQUIRE(exact_value::make(1, 1, one) == exact_status::ok);
    constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    for (const int rooms : {256, 257}) {
        CAPTURE(rooms);
        const map_space_tests::room_growth_scene fixture("rooms", rooms);
        auto view = fixture.scene().view;
        view.scope.minimum = {-1, -2};
        view.scope.maximum = {2, 1};
        view.scope.roles = roles;
        view.scope.limits.record_reads = 1;
        water_work_meter meter(water_work_limits{});
        const auto answer = prepare_water_occupied(fp, view, {{{{}, minus_one}, {one, {}}}, {}}, {}, meter);
        const auto* failure = std::get_if<water_bound_gap>(&answer);
        if (rooms == 256) {
            if (failure) {
                CHECK(failure->finding.detail.budget().view() != "MaxMembershipRooms");
                CHECK(failure->finding.detail.budget().view() != "MaxRecordReads");
            }
        } else {
            REQUIRE(failure);
            CHECK(failure->finding.detail.budget().view() == "MaxMembershipRooms");
            CHECK(failure->finding.detail.actual_count() == 257);
            CHECK(failure->finding.detail.limit() == 256);
        }
    }
}
