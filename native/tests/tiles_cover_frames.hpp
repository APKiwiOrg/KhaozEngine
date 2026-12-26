#pragma once

#include "khaoz/worlddata/tiles_read.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_placement_replay.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_trace_rows.hpp"
#include "tiles_world_replay.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::tiles::trace {

/// The layers stay out of the manifest, because these steps carry only what a sample reads.
struct cover_scene {
    test::product_input world;
    foliage_rows layers;
};

inline manifest_foliage read_foliage(row_reader& input) {
    manifest_foliage layer;
    layer.plane = integer(input);
    layer.origin_x = single(input);
    layer.origin_z = single(input);
    layer.cell_size = single(input);
    layer.width = integer(input);
    layer.height = integer(input);
    auto& density = layer.density.emplace();
    for (auto left = input.count(4); left > 0; --left)
        density.push_back(static_cast<std::byte>(input.word()));
    for (auto left = input.count(4); left > 0; --left)
        layer.allowed_underlays.push_back(static_cast<std::uint16_t>(input.word()));
    layer.exclude_indoors = input.word() != 0;
    layer.exclude_solid_objects = input.word() != 0;
    layer.door_clearance = single(input);
    layer.edge_fade = single(input);
    return layer;
}

/// A world of the placement steps, the collision kind and tags of each archetype, the tags of each object, materials
/// and unloaded regions, then its layers.
inline cover_scene read_cover_scene(row_reader& input) {
    cover_scene scene{read_placement_world(input), {}};
    auto& world = scene.world;
    if (!world.catalog)
        throw std::runtime_error("Expected a catalog");
    auto& catalog = *world.catalog;
    for (auto& archetype : catalog.archetypes) {
        archetype.collision = static_cast<collision_kind>(integer(input));
        archetype.tags = read_tags(input);
    }
    for (auto& body : world.residents)
        for (auto& object : body.objects)
            if (auto tags = read_tags(input); object)
                object->tags = std::move(tags);
    read_materials(input, catalog);
    read_unloaded(input, world.header);
    for (auto left = input.count(48); left > 0; --left)
        scene.layers.emplace_back(read_foliage(input));
    return scene;
}

} // namespace khaoz::worlddata::tiles::trace
