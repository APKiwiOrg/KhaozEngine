#include "worlddata/nav/map_handles.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cmath>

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
        const khaoz_nav_map_desc desc{sizeof(desc), KHAOZ_NATIVE_ABI_VERSION, &layer, nullptr, {}, {}, 1, 0};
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
        CHECK(grid.feet(64, 0).y == doctest::Approx(0.0));
        CHECK(std::signbit(grid.feet(64, 0).y));
    }
}
