#pragma once

#include "tiles_product_fixture.hpp"
#include "tiles_trace_rows.hpp"
#include "tiles_world_replay.hpp"

#include <string>

namespace khaoz::worlddata::tiles::trace {

inline catalog_archetype read_archetype(row_reader& input) {
    catalog_archetype row;
    row.id = read_key(input);
    row.key = required_row(row.id);
    row.source_name = std::string("placement");
    row.size_x = integer(input);
    row.size_z = integer(input);
    row.yaw_offset_degrees = single(input);
    row.is_roof = input.word() != 0;
    return row;
}

inline region_object read_object(row_reader& input) {
    region_object object;
    object.id = integer(input);
    object.archetype_id = read_key(input);
    object.x = integer(input);
    object.z = integer(input);
    object.plane = integer(input);
    object.rotation = integer(input);
    return object;
}

/// A ground world, its counted archetypes, then the counted object slots of each region.
inline test::product_input read_placement_world(row_reader& input) {
    auto world = read_ground_world(input);
    auto& archetypes = world.catalog.emplace().archetypes;
    for (auto left = input.count(20); left > 0; --left)
        archetypes.push_back(read_archetype(input));
    for (auto& body : world.residents)
        for (auto left = input.count(4); left > 0; --left) {
            auto& slot = body.objects.emplace_back();
            if (input.word() != 0)
                slot = read_object(input);
        }
    return world;
}

} // namespace khaoz::worlddata::tiles::trace
