#pragma once

#include "tiles_handover_fixture.hpp"

#include <cstddef>
#include <cstdint>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

namespace khaoz::test {

/// Gives the first region a room of four by four tiles on plane 0 and a roof over it on plane 1, whose key names "r".
inline void add_roofed_room(product_input& world) {
    namespace tiles = worlddata::tiles;
    constexpr std::size_t edge = tiles::region_edge;
    if (!world.catalog)
        throw std::logic_error("This world has no catalog");
    auto& region = world.residents.front();
    std::vector<std::uint8_t> settings(edge * edge);
    for (std::size_t z = 4; z < 8; ++z)
        for (std::size_t x = 4; x < 8; ++x)
            settings[z * edge + x] = tiles::tile_setting::Indoors;
    region.planes.front().settings.emplace(settings);
    region.objects.push_back(stored_object(std::string("roof"), {4, 4, 1}));
    tiles::catalog_archetype roof;
    roof.key = std::string("roof");
    roof.id = std::string("roof");
    roof.source_name = std::string("interiors");
    roof.mesh_ref = std::string("r");
    roof.is_roof = true;
    roof.size_x = roof.size_z = 4;
    world.catalog->archetypes.push_back(std::move(roof));
}

} // namespace khaoz::test
