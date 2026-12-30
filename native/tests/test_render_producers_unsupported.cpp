#include "khaoz/khaoz_producers.h"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstring>
#include <span>

TEST_CASE("every producer door of a library without world data answers unsupported and writes nothing") {
    khaoz_producers_terrain_chunk_result result{};
    std::memset(&result, 0x5a, sizeof(result));
    const auto untouched = result;
    const khaoz_producers_terrain_chunk_desc desc{};
    const khaoz_producers_terrain_chunk_buffers buffers{};

    CHECK(khaoz_producers_terrain_chunk(0, &desc, &buffers, &result) == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(std::ranges::equal(std::as_bytes(std::span{&result, 1}), std::as_bytes(std::span{&untouched, 1})));

    khaoz_producers_tile_ground_result ground{};
    std::memset(&ground, 0x5a, sizeof(ground));
    const auto untouched_ground = ground;
    const khaoz_producers_tile_ground_desc ground_desc{};
    const khaoz_producers_tile_ground_buffers ground_buffers{};

    CHECK(khaoz_producers_tile_ground(0, &ground_desc, &ground_buffers, &ground) == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(std::ranges::equal(std::as_bytes(std::span{&ground, 1}), std::as_bytes(std::span{&untouched_ground, 1})));
}
