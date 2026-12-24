#pragma once

#include "khaoz/worlddata/tiles_read.hpp"
#include "tiles_product_fixture.hpp"
#include "worlddata/tiles/collision_bake.hpp"
#include "worlddata/tiles/manifest_foliage.hpp"

#include <cstddef>
#include <cstdint>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

/// Foliage layers and worlds that grow them.
namespace khaoz::test::cover {

namespace tiles = khaoz::worlddata::tiles;

inline constexpr std::uint16_t soil_key = 9, water_key = 4;

inline tiles::foliage_archetype model_of(tiles::manifest_text key, float weight = 1.0F) {
    tiles::foliage_archetype model;
    model.id = std::move(key);
    model.weight = weight;
    return model;
}

/// Full density over the whole world on every material, with one plant for each two metres.
inline tiles::manifest_foliage grass_on(std::int32_t plane = 0) {
    constexpr float edge = 2147483648.0F;
    tiles::manifest_foliage layer;
    layer.id = std::string("grass");
    layer.plane = plane;
    layer.origin_x = layer.origin_z = -edge;
    layer.cell_size = edge;
    layer.width = layer.height = 3;
    layer.density.emplace(std::size_t{9}, std::byte{255});
    layer.seed = 7;
    layer.spacing = 2.0F;
    layer.scale_min = layer.scale_max = 1.0F;
    layer.archetypes.emplace().emplace_back(model_of(std::string("grass")));
    return layer;
}

inline tiles::catalog_archetype cover_archetype(std::string key, tiles::tile_dimensions size,
                                                tiles::collision_kind kind = tiles::collision_kind::solid) {
    tiles::catalog_archetype row;
    row.id = key;
    row.key = std::move(key);
    row.source_name = std::string("cover");
    row.size_x = size.x;
    row.size_z = size.z;
    row.collision = kind;
    return row;
}

/// Regions of soil on two planes, the catalog of world_catalog and the layers.
inline product_input planted_world(const std::vector<tiles::region_coord>& regions, tiles::foliage_rows layers) {
    constexpr std::size_t region_tiles = 4096;
    auto world = empty_world(2);
    world.catalog = world_catalog();
    for (const auto region : regions)
        for (auto& plane : world.residents.emplace_back(empty_region(region, 2)).planes)
            plane.underlay.emplace(region_tiles, soil_key);
    world.header.foliage_action = tiles::block_action::replace;
    world.header.foliage_layers = std::move(layers);
    return world;
}

inline tiles::manifest_foliage& layer_of(product_input& world, std::size_t index = 0) {
    if (!world.header.foliage_layers)
        throw std::logic_error("This world has no layers");
    auto& row = world.header.foliage_layers->at(index);
    if (!row)
        throw std::logic_error("This layer is null");
    return *row;
}

} // namespace khaoz::test::cover
