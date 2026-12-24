#pragma once

#include "khaoz/khaoz_tiles.h"
#include "khaoz/worlddata/tiles_read.hpp"

#include <array>
#include <cstdint>
#include <memory>

#include <doctest/doctest.h>

/// Requests of the channel reads and their answers, slot by slot.
namespace khaoz::test::channels {

namespace tiles = khaoz::worlddata::tiles;

inline constexpr std::array<std::uint32_t, 8> region_channels{
    tiles::tile_channel::Height,  tiles::tile_channel::Ground,    tiles::tile_channel::Walk,
    tiles::tile_channel::Reach,   tiles::tile_channel::Water,     tiles::tile_channel::Materials,
    tiles::tile_channel::Objects, tiles::tile_channel::Archetypes};
inline constexpr std::uint32_t every_channel = 255;
/// The public reads refuse these two.
inline constexpr std::array<std::uint32_t, 2> cover_channels{tiles::tile_channel::Cover,
                                                             tiles::tile_channel::CoverFlat};

/// One value for each slot, in the order of region_channels.
template <class Value> using slot_values = std::array<Value, 8>;

inline tiles::region_read_request request_of(const khaoz_tiles_read_context& context, tiles::region_coord region,
                                             std::int32_t plane, std::uint32_t mask) {
    return {region, plane, mask, context.expected_lineage, context.expected_binding};
}

inline slot_values<std::uint64_t> generations_of(const tiles::region_generations& read) {
    return {read.height, read.ground, read.walk, read.reach, read.water, read.materials, read.objects, read.archetypes};
}

/// What `value` gives for each slot.
template <class Value> auto each_slot(const tiles::tile_region_products& from, Value value) {
    return std::array{value(from.height), value(from.ground),    value(from.walk),    value(from.reach),
                      value(from.water),  value(from.materials), value(from.objects), value(from.archetypes)};
}

inline slot_values<std::shared_ptr<const void>> handles_of(const tiles::tile_region_products& products) {
    return each_slot(products, [](const auto& slot) { return std::shared_ptr<const void>(slot); });
}

/// Zero for an empty slot.
inline slot_values<std::uint64_t> generations_of(const tiles::tile_region_products& products) {
    return each_slot(products, [](const auto& slot) { return slot ? slot->generation : std::uint64_t{0}; });
}

inline tiles::tile_region_products admitted_products(tiles::tile_product_cache& cache,
                                                     const worlddata::version_lease& snapshot,
                                                     const tiles::region_read_request& request) {
    tiles::tile_region_products read;
    tiles::region_read_refusal refusal{};
    REQUIRE(read_region_products(cache, snapshot, request, read, refusal) == KHAOZ_OK);
    return read;
}

inline std::shared_ptr<const tiles::world_description> admitted_description(tiles::tile_product_cache& cache,
                                                                            const worlddata::version_lease& snapshot,
                                                                            std::uint64_t lineage) {
    std::shared_ptr<const tiles::world_description> read;
    tiles::region_read_refusal refusal{};
    REQUIRE(read_world_description(cache, snapshot, lineage, read, refusal) == KHAOZ_OK);
    REQUIRE((read != nullptr));
    return read;
}

} // namespace khaoz::test::channels
