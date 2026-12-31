#include "nav_search_fixture.hpp"
#include "worlddata/nav/map_handles.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cmath>
#include <tuple>

using namespace khaoz::worlddata::nav;

TEST_SUITE("nav_map") {
    TEST_CASE("pages own the cells and retain directed exits across a page boundary") {
        std::array<uint16_t, 130> clearance{};
        std::array<uint8_t, 130> accepted{};
        std::array<uint8_t, 130> exits{};
        std::array<float, 130> resting{};
        clearance[63] = clearance[64] = 4;
        accepted[63] = accepted[64] = 1;
        resting[64] = -0.0F;
        exits[63] = 1;
        const khaoz_nav_layer layer{130,
                                    1,
                                    0.25F,
                                    0,
                                    0,
                                    0,
                                    -1,
                                    1,
                                    1,
                                    0,
                                    1,
                                    0,
                                    clearance.data(),
                                    nullptr,
                                    resting.data(),
                                    accepted.data(),
                                    exits.data()};
        const khaoz_nav_map_desc desc{sizeof(desc), khaoz_native_abi_version(), &layer, nullptr, {}, {}, 1, 0};
        khaoz_worldstore_token token{};
        REQUIRE(khaoz_nav_map_create(&desc, &token) == KHAOZ_OK);
        std::shared_ptr<const view> held;
        REQUIRE(acquire_view(token, held) == KHAOZ_OK);
        REQUIRE(khaoz_nav_map_release(token) == KHAOZ_OK);
        exits.fill(0);
        resting.fill(1);
        const auto& grid = held->owner->layers.front();
        const auto* first = grid.page_at(63, 0);
        const auto* second = grid.page_at(64, 0);
        REQUIRE(first);
        REQUIRE(second);
        CHECK(first != second);
        CHECK(grid.page_at(129, 0) == nullptr);
        CHECK(grid.key(63, 0) != grid.key(64, 0));
        CHECK(first->cells[page::offset(63, 0)].exits == 1);
        CHECK(second->cells[page::offset(64, 0)].exits == 0);
        CHECK(grid.feet(64, 0).y == 0.0F);
        CHECK(std::signbit(grid.feet(64, 0).y));
    }
    TEST_CASE("a map with columns tries the links of a cell by kind, place and height, the others as they are given") {
        nav_test::search_map input(4, 4, 3);
        // The last layer is the lowest, so its number says the opposite of its height.
        for (auto& height : input.surfaces[2])
            height = -1.0F;
        const auto link = [&](uint8_t kind, int32_t layer, int32_t x, int32_t z) {
            input.links.push_back({0, 1, 1, layer, x, z, 9.0F, 0, kind, 0, {}});
        };
        link(KHAOZ_NAV_LINK_DROP, 1, 2, 2);
        link(KHAOZ_NAV_LINK_DROP, 2, 2, 2);
        link(KHAOZ_NAV_LINK_STAIR, 1, 2, 1);
        link(KHAOZ_NAV_LINK_STAIR, 1, 0, 1);
        link(KHAOZ_NAV_LINK_DROP, 1, 3, 0);
        link(KHAOZ_NAV_LINK_STAIR, 1, 1, 0);
        using target = std::tuple<int, int, int, int>;
        const auto tried = [](const map& owner) {
            std::vector<target> targets;
            for (const auto& row : owner.links({0, 1, 1}))
                targets.emplace_back(row.kind, row.to_z, row.to_x, row.to_layer);
            return targets;
        };
        const std::vector<target> ordered{{0, 0, 1, 1}, {0, 1, 0, 1}, {0, 1, 2, 1},
                                          {2, 0, 3, 1}, {2, 2, 2, 2}, {2, 2, 2, 1}};
        CHECK(tried(*input.make().owner) == ordered);
        std::ranges::reverse(input.links);
        CHECK(tried(*input.make().owner) == ordered);

        khaoz_nav_map_desc guarded{};
        guarded.layers = input.layers.data();
        guarded.links = input.links.data();
        guarded.layer_count = 3;
        guarded.link_count = static_cast<uint32_t>(input.links.size());
        std::vector<std::vector<uint8_t>> accepted(3, std::vector<uint8_t>(16, 1));
        for (std::size_t i = 0; i < 3; ++i)
            input.layers[i].accepted = accepted[i].data();
        std::shared_ptr<const map> owner;
        REQUIRE(make_map(guarded, owner) == KHAOZ_OK);
        CHECK(tried(*owner).front() == target{0, 0, 1, 1});
        CHECK(tried(*owner).back() == target{2, 2, 2, 1});
        CHECK(tried(*owner)[1] == target{2, 0, 3, 1});
    }
}
