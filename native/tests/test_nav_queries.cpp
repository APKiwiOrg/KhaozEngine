#include "worlddata/nav/column_total.hpp"

#include "nav_test_fixture.hpp"
#include "worlddata/nav/map_ground.hpp"

#include <array>
#include <barrier>
#include <cmath>
#include <thread>

using namespace khaoz::worlddata::nav;

namespace {

struct fixture {
    std::array<uint16_t, 8> clearance;
    std::array<uint8_t, 8> accepted;
    std::array<uint8_t, 8> exits{};
    std::array<float, 8> surface{};
    std::array<float, 8> resting{};
    std::array<uint32_t, 9> starts{0, 1, 2, 3, 4, 5, 6, 7, 8};
    std::array<khaoz_nav_surface, 10> columns{};
    khaoz_nav_layer grid{4,
                         2,
                         1,
                         0,
                         0,
                         0,
                         -5,
                         5,
                         1,
                         0,
                         1,
                         0,
                         clearance.data(),
                         surface.data(),
                         resting.data(),
                         accepted.data(),
                         exits.data()};
    khaoz_nav_map_desc input{sizeof(input),
                             khaoz_native_abi_version(),
                             &grid,
                             nullptr,
                             {starts.data(), columns.data(), 4, 2, 0, 0, 4, 2, 1, 0},
                             {0.125, 0.8, 0.25, 0.25, 0, 0, 1, {}},
                             1,
                             0};

    fixture() {
        clearance.fill(4);
        accepted.fill(1);
        columns.fill({0, 2, 0});
    }

    void create(nav_test::token& token) const { REQUIRE(khaoz_nav_map_create(&input, &token.value) == KHAOZ_OK); }
};

bool allowed(khaoz_worldstore_token token, khaoz_nav_segment segment, uint32_t rule = KHAOZ_NAV_SEGMENT_FOOTPRINT) {
    uint8_t answer = 7;
    REQUIRE(khaoz_nav_check_segments(token, rule, &segment, 1, &answer) == KHAOZ_OK);
    REQUIRE(answer <= 1);
    return answer != 0;
}

} // namespace

TEST_SUITE("nav_queries") {

    TEST_CASE("the column query refuses a total past the output count limit") {
        khaoz::worlddata::nav::column_total total;
        constexpr auto limit = std::numeric_limits<uint32_t>::max();
        total.add(limit);
        CHECK(total.count() == limit);
        total.add(1);
        CHECK_FALSE(total.count().has_value());
    }

    TEST_CASE("map rejects a malformed descriptor or graph before returning a token") {
        fixture data;
        khaoz_nav_link link{0, 0, 0, 0, 1, 0, 1, 0, KHAOZ_NAV_LINK_STAIR, 0, {}};
        SUBCASE("descriptor size") { --data.input.byte_size; }
        SUBCASE("layer dimensions") { data.grid.width = 0; }
        SUBCASE("turned layer") {
            data.grid.yaw_radians = 1.5F;
            data.grid.cell_yaw_cosine = std::cos(1.5F);
            data.grid.cell_yaw_sine = std::sin(1.5F);
        }
        SUBCASE("oversized layer dimensions") {
            data.grid.width = std::numeric_limits<int32_t>::max();
            data.grid.height = std::numeric_limits<int32_t>::max();
        }
        SUBCASE("exit to a raw passable but unaccepted cell") {
            data.exits[0] = 1;
            data.accepted[1] = 0;
        }
        SUBCASE("link outside its layer") {
            link.to_x = data.grid.width;
            data.input.links = &link;
            data.input.link_count = 1;
        }
        SUBCASE("descending capture prefixes") { data.starts[4] = 2; }
        SUBCASE("capture prefix begins after the first surface") { data.starts[0] = 1; }
        nav_test::token token;
        CHECK(khaoz_nav_map_create(&data.input, &token.value) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(token.value == 0);
    }

    TEST_CASE("navigation refuses overlapping output storage and retired handles") {
        fixture data;
        union {
            khaoz_nav_map_desc input;
            khaoz_worldstore_token output;
        } aliased_desc{data.input};
        REQUIRE(khaoz_nav_map_create(&aliased_desc.input, &aliased_desc.output) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(aliased_desc.input.byte_size == sizeof(aliased_desc.input));
        nav_test::token token;
        data.create(token);
        union {
            khaoz_nav_segment input;
            uint8_t output;
        } aliased_segment{{{0.5F, 0, 0.5F}, {1.5F, 0, 0.5F}}};
        CHECK(khaoz_nav_check_segments(token.value, KHAOZ_NAV_SEGMENT_WALK, &aliased_segment.input, 1,
                                       &aliased_segment.output) == KHAOZ_ERROR_INVALID_ARGUMENT);
        std::array<uint32_t, 2> starts{};
        CHECK(khaoz_nav_read_columns(token.value, 0, 0, 1, 1, starts.data(), nullptr, 0, starts.data()) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        const auto retired = token.value;
        REQUIRE(khaoz_nav_map_release(retired) == KHAOZ_OK);
        token.value = 0;
        uint8_t answer{};
        CHECK(khaoz_nav_check_segments(retired, KHAOZ_NAV_SEGMENT_WALK, &aliased_segment.input, 1, &answer) ==
              KHAOZ_ERROR_STALE_HANDLE);
        CHECK(khaoz_nav_map_release(retired) == KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("sliced walk checks use directed exits and spend whole C sharp operations") {
        fixture data;
        data.exits[0] = 1;
        nav_test::token token;
        data.create(token);
        const khaoz_nav_vector a{0.5F, 0, 0.5F};
        const khaoz_nav_vector b{1.5F, 0, 0.5F};
        CHECK(allowed(token.value, {a, b}, KHAOZ_NAV_SEGMENT_WALK));
        CHECK_FALSE(allowed(token.value, {b, a}, KHAOZ_NAV_SEGMENT_WALK));
        const map_ground ground(*token.hold());
        segment_request request(ground, {a, b}, true);
        CHECK(request.advance(2) == 3);
        CHECK(request.next() == operation::footprint_row);
        CHECK(request.advance(7) == 3);
        CHECK(request.next() == operation::footprint_column);
        CHECK(request.advance(7) == 7);
        CHECK(request.advance() == 49);
        CHECK(request.accepted());
        CHECK(request.next() == operation::done);
    }

    TEST_CASE("stacked captured surfaces are selected by height before applying exclusions") {
        fixture data;
        data.starts = {0, 2, 3, 4, 5, 6, 7, 8, 9};
        data.columns[0] = {0, 2, 4};
        data.columns[1] = {2, 2, 2};
        data.input.body.surface_reach = 2;
        nav_test::token token;
        data.create(token);
        nav_test::token excluded;
        REQUIRE(khaoz_nav_map_exclude(token.value, 4, &excluded.value) == KHAOZ_OK);
        const khaoz_nav_vector low{0.5F, 0, 0.5F};
        const khaoz_nav_vector seam{0.5F, 1, 0.5F};
        const khaoz_nav_vector high{0.5F, 2, 0.5F};
        CHECK(allowed(token.value, {seam, seam}));
        CHECK_FALSE(allowed(excluded.value, {low, low}));
        CHECK_FALSE(allowed(excluded.value, {seam, seam}));
        CHECK(allowed(excluded.value, {high, high}));
    }

    TEST_CASE("nonempty columns have continuous exclusion support across all height bands") {
        fixture data;
        std::size_t count = 2;
        data.columns[0].height = -2;
        data.columns[1].height = 2;
        SUBCASE("two equal heights") {
            data.columns[0].height = 0;
            data.columns[1].height = 0;
        }
        SUBCASE("three distinct heights") {
            count = 3;
            data.columns[1].height = 0;
            data.columns[2].height = 2;
        }
        SUBCASE("three surfaces with duplicate heights") {
            count = 3;
            data.columns[1].height = 0;
            data.columns[2].height = 0;
        }
        for (std::size_t i = 1; i < data.starts.size(); ++i)
            data.starts[i] = static_cast<uint32_t>(i + count - 1);
        nav_test::token token;
        data.create(token);
        const auto view = token.hold();
        for (float height : {-100.0F, -2.0F, -1.0F, 0.0F, 1.0F, 2.0F, 100.0F}) {
            const khaoz_nav_vector feet{0.5F, height, 0.5F};
            CHECK(footprint_allows(*view->owner, {feet, feet}, 8, footprint_rule::exclusions));
        }
    }

    TEST_CASE("a footprint reaches a companion column that has no graph cell") {
        fixture data;
        data.input.body.radius = 0.4;
        data.clearance[0] = 0;
        data.accepted[0] = 0;
        data.columns[0].areas = 4;
        nav_test::token token;
        data.create(token);
        nav_test::token view;
        REQUIRE(khaoz_nav_map_exclude(token.value, 4, &view.value) == KHAOZ_OK);
        const khaoz_nav_vector edge{1.25F, 0, 0.5F};
        CHECK(allowed(token.value, {edge, edge}));
        CHECK_FALSE(allowed(view.value, {edge, edge}));
        const khaoz_nav_vector away{2.5F, 0, 0.5F};
        CHECK(allowed(view.value, {away, away}));
    }

    TEST_CASE("walk endpoint resolution uses swimming resting heights and the required liquid area") {
        fixture data;
        data.input.body.required_areas = 2;
        data.input.body.surface_reach = 1;
        data.resting[0] = 0.75F;
        data.columns[0].areas = 2;
        nav_test::token token;
        data.create(token);
        const khaoz_nav_vector afloat{0.5F, 0.75F, 0.5F};
        const khaoz_nav_vector bottom{0.5F, 0, 0.5F};
        const khaoz_nav_vector dry{1.5F, 0, 0.5F};
        CHECK(allowed(token.value, {afloat, afloat}, KHAOZ_NAV_SEGMENT_WALK));
        CHECK_FALSE(allowed(token.value, {bottom, bottom}, KHAOZ_NAV_SEGMENT_WALK));
        CHECK_FALSE(allowed(token.value, {dry, dry}));
    }

    TEST_CASE("two threads acquire the same new exclusion view and share its immutable results") {
        fixture data;
        data.columns[1].areas = 4;
        data.exits[0] = 1;
        data.clearance[3] = 0;
        data.accepted[3] = 0;
        data.starts[4] = 3;
        nav_test::token token;
        data.create(token);
        std::barrier gate(2);
        std::array<khaoz_status, 2> statuses{};
        std::array<nav_test::token, 2> views;
        const auto request = [&](std::size_t i) {
            gate.arrive_and_wait();
            statuses[i] = khaoz_nav_map_exclude(token.value, 4, &views[i].value);
        };
        {
            const std::jthread first(request, 0);
            const std::jthread second(request, 1);
        }
        for (std::size_t i = 0; i < views.size(); ++i) {
            REQUIRE(statuses[i] == KHAOZ_OK);
            const auto view = views[i].hold();
            const auto* page = view->owner->layers.front().page_at(0, 0);
            REQUIRE(page);
            CHECK(view->refused(*page, 0).exits == 1);
            CHECK(view->refused(*page, 1).cell);
        }
    }

    TEST_CASE("goal and rectangle reads preserve row order and probe buffer capacity") {
        fixture data;
        data.accepted[1] = 0;
        data.resting[0] = -0.0F;
        data.columns[5].areas = 4;
        nav_test::token token;
        data.create(token);
        const khaoz_nav_vector anchor{1, 0, 1};
        uint32_t needed{};
        CHECK(khaoz_nav_list_cells(token.value, anchor, 0.5F, nullptr, 0, &needed) ==
              KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        REQUIRE(needed == 3);
        std::array<khaoz_nav_cell, 3> cells{};
        REQUIRE(khaoz_nav_list_cells(token.value, anchor, 0.5F, cells.data(), 3, &needed) == KHAOZ_OK);
        CHECK(cells[0].x == 0);
        CHECK(cells[0].z == 0);
        CHECK(std::signbit(cells[0].feet.y));
        CHECK(cells[1].x == 0);
        CHECK(cells[1].z == 1);
        CHECK(cells[2].x == 1);
        CHECK(cells[2].z == 1);

        std::array<uint32_t, 3> starts{9, 9, 9};
        std::array<khaoz_nav_surface, 2> surfaces{{{0, 0, 9}, {0, 0, 9}}};
        CHECK(khaoz_nav_read_columns(token.value, 1, 0, 1, 2, starts.data(), surfaces.data(), 1, &needed) ==
              KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(needed == 2);
        CHECK(starts[0] == 9);
        CHECK(surfaces[0].areas == 9);
        REQUIRE(khaoz_nav_read_columns(token.value, 1, 0, 1, 2, starts.data(), surfaces.data(), 2, &needed) ==
                KHAOZ_OK);
        CHECK((starts == std::array<uint32_t, 3>{0, 1, 2}));
        CHECK(surfaces[0].areas == 0);
        CHECK(surfaces[1].areas == 4);
    }

    TEST_CASE("only a plain grid measures its goal cells against the body") {
        fixture data;
        data.input.body.radius = 2.5;
        uint32_t expected = 4;
        SUBCASE("graph") {}
        SUBCASE("plain grid") {
            data.grid.accepted = nullptr;
            data.grid.exits = nullptr;
            khaoz_worldstore_token none = 0;
            CHECK(khaoz_nav_map_create(&data.input, &none) == KHAOZ_ERROR_INVALID_ARGUMENT);
            data.input.columns = {};
            expected = 0;
        }
        nav_test::token token;
        data.create(token);
        std::array<khaoz_nav_cell, 4> cells{};
        uint32_t needed = 9;
        REQUIRE(khaoz_nav_list_cells(token.value, {1, 0, 1}, 0.5F, cells.data(), 4, &needed) == KHAOZ_OK);
        CHECK(needed == expected);
    }

    TEST_CASE("ordered terrain links in a page use their shell area and endpoint footprints") {
        fixture data;
        const std::array<khaoz_nav_link, 4> links{{
            {0, 1, 0, 0, 2, 0, 1, 0, KHAOZ_NAV_LINK_HOP, 0, {}},
            {0, 0, 0, 0, 2, 0, 2, 8, KHAOZ_NAV_LINK_DROP, 1, {}},
            {0, 0, 0, 0, 3, 0, 3, 0, KHAOZ_NAV_LINK_STAIR, 0, {}},
            {0, 0, 0, 0, 2, 0, 4, 8, KHAOZ_NAV_LINK_STAIR, 1, {}},
        }};
        data.input.links = links.data();
        data.input.link_count = static_cast<uint32_t>(links.size());
        data.columns[2].areas = 4;
        nav_test::token token;
        data.create(token);
        nav_test::token shell, endpoint, combined;
        REQUIRE(khaoz_nav_map_exclude(token.value, 8, &shell.value) == KHAOZ_OK);
        REQUIRE(khaoz_nav_map_exclude(token.value, 4, &endpoint.value) == KHAOZ_OK);
        REQUIRE(khaoz_nav_map_exclude(shell.value, 4, &combined.value) == KHAOZ_OK);
        const auto view = combined.hold();
        const auto* page = view->owner->layers.front().page_at(0, 0);
        REQUIRE(page);
        const auto first = page->links_at(0);
        REQUIRE(first.size() == 3);
        CHECK(first[0].kind == KHAOZ_NAV_LINK_STAIR);
        CHECK(first[0].to_x == 2);
        CHECK(first[1].kind == KHAOZ_NAV_LINK_STAIR);
        CHECK(first[1].to_x == 3);
        CHECK(first[2].kind == KHAOZ_NAV_LINK_DROP);
        CHECK(shell.hold()->refuses_link(*page, 0));
        CHECK_FALSE(shell.hold()->refuses_link(*page, 1));
        CHECK(shell.hold()->refuses_link(*page, 2));
        CHECK(endpoint.hold()->refuses_link(*page, 0));
        CHECK(view->refuses_link(*page, 0));
        CHECK(view->refuses_link(*page, 1));
    }

} // TEST_SUITE
