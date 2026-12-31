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

    CHECK(khaoz_producers_tile_ground(0, &ground_desc, &ground) == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(std::ranges::equal(std::as_bytes(std::span{&ground, 1}), std::as_bytes(std::span{&untouched_ground, 1})));

    khaoz_producers_interiors_state state{};
    std::memset(&state, 0x5a, sizeof(state));
    const auto untouched_state = state;
    const khaoz_tiles_read_context context{};
    CHECK(khaoz_producers_tile_interiors_generation(0, &context, &state) == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(std::ranges::equal(std::as_bytes(std::span{&state, 1}), std::as_bytes(std::span{&untouched_state, 1})));

    khaoz_producers_interior_meshes_result meshes{};
    std::memset(&meshes, 0x5a, sizeof(meshes));
    const auto untouched_meshes = meshes;
    CHECK(khaoz_producers_tile_interiors_meshes(0, &context, &meshes) == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(std::ranges::equal(std::as_bytes(std::span{&meshes, 1}), std::as_bytes(std::span{&untouched_meshes, 1})));

    khaoz_producers_tile_interiors_result field{};
    std::memset(&field, 0x5a, sizeof(field));
    const auto untouched_field = field;
    const khaoz_producers_tile_interiors_desc field_desc{};
    CHECK(khaoz_producers_tile_interiors(0, &field_desc, &field) == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(std::ranges::equal(std::as_bytes(std::span{&field, 1}), std::as_bytes(std::span{&untouched_field, 1})));

    khaoz_producers_ground_cover_result cover{};
    std::memset(&cover, 0x5a, sizeof(cover));
    const auto untouched_cover = cover;
    const khaoz_producers_ground_cover_desc cover_desc{};

    CHECK(khaoz_producers_ground_cover(0, &cover_desc, &cover) == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(std::ranges::equal(std::as_bytes(std::span{&cover, 1}), std::as_bytes(std::span{&untouched_cover, 1})));

    khaoz_producers_window_plants_result plants{};
    std::memset(&plants, 0x5a, sizeof(plants));
    const auto untouched_plants = plants;
    const khaoz_producers_window_plants_desc plants_desc{};
    CHECK(khaoz_producers_window_plants(0, &plants_desc, &plants) == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(std::ranges::equal(std::as_bytes(std::span{&plants, 1}), std::as_bytes(std::span{&untouched_plants, 1})));
}
