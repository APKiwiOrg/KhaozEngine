#pragma once

#include "tiles_placement_replay.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_trace_rows.hpp"
#include "worlddata/tiles/collision_bake.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <string>
#include <utility>
#include <vector>

namespace khaoz::worlddata::tiles::trace {

inline std::optional<catalog_surface> read_surface(row_reader& input) {
    if (input.word() == 0)
        return std::nullopt;
    catalog_surface surface;
    surface.height = single(input);
    const auto given = input.word();
    const auto extent = [&](unsigned bit) {
        const auto value = single(input);
        return ((given >> bit) & 1U) != 0 ? std::optional(value) : std::nullopt;
    };
    surface.min_x = extent(0);
    surface.max_x = extent(1);
    surface.min_z = extent(2);
    surface.max_z = extent(3);
    return surface;
}

/// A placement world, then a surface list for each of its archetypes. A length of -1 is no list.
inline test::product_input read_walk_world(row_reader& input) {
    auto world = read_placement_world(input);
    if (!world.catalog)
        return world;
    for (auto& archetype : world.catalog->archetypes)
        if (auto left = integer(input); left >= 0)
            for (auto& surfaces = archetype.walk_surfaces.emplace(); left > 0; --left)
                surfaces.push_back(read_surface(input));
    return world;
}

} // namespace khaoz::worlddata::tiles::trace

/// Worlds of objects with walk surfaces.
namespace khaoz::test::walk {

using slots = std::vector<std::optional<tiles::catalog_surface>>;

/// Ground at one height on the first plane. The others have no heights of their own.
inline tiles::region_block level(tiles::region_coord coord, std::int16_t height_cm,
                                 std::vector<std::optional<tiles::region_object>> objects, std::size_t planes = 1) {
    constexpr std::size_t tiles_per_region = 4096;
    auto body = empty_region(coord, planes);
    body.planes.front().heights.emplace(tiles_per_region, height_cm);
    body.objects = std::move(objects);
    return body;
}

inline tiles::region_object stored_object(tiles::manifest_text key, tiles::tile_coord tile, std::int32_t rotation = 0) {
    tiles::region_object object;
    object.id = -9;
    object.archetype_id = std::move(key);
    object.x = tile.x;
    object.z = tile.z;
    object.plane = tile.plane;
    object.rotation = rotation;
    return object;
}

inline tiles::catalog_archetype walkable(tiles::manifest_text key, tiles::tile_dimensions size,
                                         std::optional<slots> surfaces) {
    tiles::catalog_archetype row;
    row.id = key;
    row.key = std::move(key);
    row.source_name = std::string("walk");
    row.size_x = size.x;
    row.size_z = size.z;
    row.walk_surfaces = std::move(surfaces);
    return row;
}

inline tiles::catalog_surface deck(float height) { return {height, {}, {}, {}, {}}; }

inline product_input world_of(std::vector<tiles::region_block> residents,
                              std::vector<tiles::catalog_archetype> archetypes) {
    auto input = empty_world(static_cast<std::int32_t>(residents.front().planes.size()));
    input.residents = std::move(residents);
    input.catalog.emplace().archetypes = std::move(archetypes);
    return input;
}

} // namespace khaoz::test::walk
