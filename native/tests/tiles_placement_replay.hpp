#pragma once

#include "tiles_product_fixture.hpp"
#include "tiles_trace_rows.hpp"
#include "tiles_world_replay.hpp"

#include <optional>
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

inline catalog_box read_box(row_reader& input) {
    catalog_box box;
    for (auto* value : {&box.min_x, &box.max_x, &box.min_y, &box.max_y, &box.min_z, &box.max_z, &box.yaw_degrees})
        *value = single(input);
    return box;
}

/// The collision kind and the box list of each archetype in a world. A length of -1 is no list.
inline void read_box_lists(row_reader& input, test::product_input& world) {
    if (!world.catalog)
        return;
    for (auto& archetype : world.catalog->archetypes) {
        archetype.collision = static_cast<collision_kind>(integer(input));
        if (auto left = integer(input); left >= 0)
            for (auto& boxes = archetype.collision_boxes.emplace(); left > 0; --left)
                boxes.push_back(input.word() != 0 ? std::optional(read_box(input)) : std::nullopt);
    }
}

} // namespace khaoz::worlddata::tiles::trace
