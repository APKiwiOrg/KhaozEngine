#pragma once

#include "tiles_clearance_fixture.hpp"
#include "tiles_placement_replay.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_trace_rows.hpp"
#include "tiles_world_replay.hpp"
#include "worlddata/tiles/clearance_query.hpp"

#include <stdexcept>
#include <string>
#include <utility>
#include <variant>

/// Readers of the worlds and mesh sources in the clearance rule and report steps.
namespace khaoz::worlddata::tiles::trace {

/// What the source of a scene gives for one reference.
struct mesh_source {
    std::u16string reference;
    std::variant<test::mesh_input, acquisition_fault> given;
};

inline mesh_source read_source(row_reader& input) {
    mesh_source source{required_row(ordinal_key(required_row(read_text(input)))), {}};
    switch (const auto outcome = input.word(); outcome) {
    case 0:
        source.given = read_mesh(input);
        break;
    case 2:
        source.given = acquisition_fault::missing;
        break;
    case 3:
        source.given = acquisition_fault::null_success;
        break;
    case 4:
        source.given = acquisition_fault::argument_failure;
        break;
    default:
        throw std::runtime_error("Unknown source outcome " + std::to_string(outcome));
    }
    return source;
}

/// A placement world, the settings, the texts of each archetype, then the tags of each object.
inline test::product_input read_rule_world(row_reader& input) {
    auto world = read_placement_world(input);
    world.header.clearance_action = block_action::replace;
    auto& settings = world.header.clearance.emplace();
    settings.mesh_root = std::string("meshes");
    settings.cell_size = single(input);
    settings.waiver_tag = read_text(input);
    auto& rules = settings.rules.emplace();
    for (auto left = input.count(16); left > 0; --left) {
        auto& rule = rules.emplace_back().emplace();
        rule.name = read_text(input);
        rule.subject_tags = read_tags(input);
        rule.obstacle_tags = read_tags(input);
        rule.tolerance = single(input);
    }
    auto catalog = test::taken(std::move(world.catalog));
    for (auto& archetype : catalog.archetypes) {
        archetype.id = read_text(input);
        archetype.mesh_ref = read_text(input);
        archetype.tags = read_tags(input);
    }
    world.catalog = std::move(catalog);
    for (auto& body : world.residents)
        for (auto& object : body.objects)
            if (object)
                object->tags = read_tags(input);
    return world;
}

} // namespace khaoz::worlddata::tiles::trace
