#include "counted_allocations.hpp"
#include "nav_search_fixture.hpp"

using namespace khaoz::worlddata::nav;

TEST_SUITE("nav_search_allocations") {

    TEST_CASE("warmed searches allocate nothing and reuse the same workspace after abandonment and a different map") {
        nav_test::search_map long_input(150, 1);
        for (int x = 0; x < 149; ++x)
            long_input.exits[0][long_input.index(x, 0)] = 1;
        long_input.links = {{0, 0, 0, 0, 2, 0, 5.0F, 0, KHAOZ_NAV_LINK_HOP, 0, {}}};
        const auto long_map = long_input.make();
        nav_test::search_map other_input(2, 1);
        other_input.exits[0][0] = 1;
        other_input.links = {{0, 0, 0, 0, 1, 0, 0.5F, 0, KHAOZ_NAV_LINK_HOP, 0, {}}};
        const auto other_map = other_input.make();
        search_workspace workspace;
        ground_search search(workspace);
        const auto long_request = nav_test::question(long_map, {0, 0, 0}, {0, 149, 0});
        const auto first = nav_test::run(search, long_map, long_request);
        REQUIRE(first.status == search_status::complete);
        const auto capacity = workspace.storage_bytes();
        const auto before = khaoz::test::scalar_allocations();
        const auto second = nav_test::run(search, long_map, long_request);
        const auto after = khaoz::test::scalar_allocations();
        CHECK(second.price == 149.0);
        CHECK(after == before);
        CHECK(workspace.storage_bytes() == capacity);

        search.begin(long_map, long_request);
        search.run(300);
        REQUIRE(search.result().state == search_state::work_limit);
        const auto alternate = nav_test::question(other_map, {0, 0, 0}, {0, 1, 0});
        const auto result = nav_test::run(search, other_map, alternate);
        CHECK(result.status == search_status::complete);
        CHECK(result.price == 0.5);
        REQUIRE(result.route.size() == 2);
        CHECK(result.route.back().incoming == incoming_edge::hop);
        CHECK(workspace.storage_bytes() == capacity);

        const auto short_request = nav_test::question(long_map, {0, 0, 0}, {0, 17, 0});
        const auto short_result = nav_test::run(search, long_map, short_request);
        CHECK(short_result.price == 17.0);
        CHECK(workspace.storage_bytes() == capacity);
    }
}
