#pragma once

#include "tiles_channel_edits.hpp"
#include "tiles_cover_fixture.hpp"
#include "tiles_product_fixture.hpp"

#include <cstddef>
#include <cstdint>
#include <iterator>
#include <limits>
#include <string>
#include <utility>
#include <vector>

/// Worlds with foliage and the edits that take plants from region (0, 0) or give them back.
namespace khaoz::test::channels {

inline std::vector<channel_at> cover_moves() {
    return {{tiles::tile_channel::Cover, home}, {tiles::tile_channel::CoverFlat, home}};
}

inline tiles::manifest_foliage grass_with(float door_clearance) {
    auto layer = cover::grass_on();
    layer.door_clearance = door_clearance;
    return layer;
}

inline auto set_clearance(float metres) {
    return [=](product_input& world) { cover::layer_of(world).door_clearance = metres; };
}

inline auto set_side(std::int32_t tiles_long) {
    return [=](product_input& world) { catalog_of(world).archetypes.back().size_x = tiles_long; };
}

inline tiles::catalog_archetype door_of(tiles::tile_dimensions size) {
    auto row = cover::cover_archetype("door", size, tiles::collision_kind::none);
    row.tags = tiles::manifest_text_rows{std::string("door")};
    return row;
}

/// Adds the object and takes it away again. Both have to move the plants of region (0, 0).
inline void add_visit(edit_script& script, const std::string& name, tiles::region_coord source,
                      const tiles::region_object& object) {
    script.edits.push_back({name + " appears", put_object(source, object), cover_moves()});
    script.edits.push_back({name + " goes", drop_object(source), cover_moves()});
}

/// Solids and roofs of 100 by 1 tiles that start two regions away. Half a side would keep them out.
inline edit_script long_solids() {
    constexpr tiles::region_coord west{-2, 0}, south{0, -2};
    edit_script script{"long solids", cover::planted_world({home, west, south}, {cover::grass_on()}), {}};
    auto roof = cover::cover_archetype("roof", {100, 1}, tiles::collision_kind::none);
    roof.is_roof = true;
    auto& archetypes = catalog_of(script.world).archetypes;
    archetypes.push_back(cover::cover_archetype("beam", {100, 1}));
    archetypes.push_back(std::move(roof));
    add_visit(script, "the solid from the west", west, stored_object("beam", {-66, 10, 0}));
    add_visit(script, "the solid from the south", south, stored_object("beam", {10, -66, 0}, 1));
    add_visit(script, "the roof from the west", west, stored_object("roof", {-66, 20, 1}));
    add_visit(script, "the roof from the south", south, stored_object("roof", {20, -66, 1}, 3));
    return script;
}

/// Each side of the gate is inside the bound, but not half of it with the clearance.
inline edit_script door_of_a_wide_object() {
    constexpr tiles::region_coord west{-2, 0}, south{0, -2};
    edit_script script{"door of a wide object", cover::planted_world({home, west, south}, {grass_with(40.0F)}), {}};
    catalog_of(script.world).archetypes.push_back(door_of({62, 1}));
    add_visit(script, "the door from the west", west, stored_object("door", {-66, 10, 0}));
    add_visit(script, "the door from the south", south, stored_object("door", {10, -66, 0}, 1));
    return script;
}

/// Its middle lies 120 tiles or half of the coordinate range before its anchor.
inline edit_script doors_of_negative_size() {
    constexpr std::int32_t half_range = 1'073'741'824, far_axis = half_range / tiles::region_edge;
    constexpr tiles::region_coord east{2, 0}, north{0, 2}, far_east{far_axis, 0}, far_north{0, far_axis};
    edit_script script{"doors of negative size",
                       cover::planted_world({home, east, north, far_east, far_north}, {grass_with(6.0F)}),
                       {}};
    auto& archetypes = catalog_of(script.world).archetypes;
    archetypes.push_back(door_of({-240, 1}));
    archetypes.push_back(door_of({std::numeric_limits<std::int32_t>::min(), 1}));
    archetypes.back().id = archetypes.back().key = std::string("least");
    add_visit(script, "the door from the east", east, stored_object("door", {130, 10, 0}));
    add_visit(script, "the door from the north", north, stored_object("door", {10, 130, 0}, 1));
    add_visit(script, "the smallest size from the east", far_east, stored_object("least", {half_range + 10, 10, 0}));
    add_visit(script, "the smallest size from the north", far_north,
              stored_object("least", {10, half_range + 10, 0}, 1));
    return script;
}

/// With one tile of footprint a clearance of 61 metres is inside the bound and half a metre more is not. The door is 65
/// metres from region (0, 0).
inline edit_script clearance_past_the_bound() {
    constexpr tiles::region_coord east{2, 0};
    edit_script script{"clearance past the bound", cover::planted_world({home, east}, {grass_with(61.0F)}), {}};
    catalog_of(script.world).archetypes.push_back(door_of({2, 1}));
    put_object(east, stored_object("door", {128, 10, 0}))(script.world);
    script.edits.push_back({"61.5 metres", set_clearance(61.5F), {}});
    script.edits.push_back({"70 metres", set_clearance(70.0F), cover_moves()});
    script.edits.push_back({"the door goes", drop_object(east), cover_moves()});
    script.edits.push_back({"the door returns", put_object(east, stored_object("door", {128, 10, 0})), cover_moves()});
    script.edits.push_back({"61 metres again", set_clearance(61.0F), cover_moves()});
    return script;
}

/// One solid stands in the next region and one behind it. The second reaches in from 65 tiles on.
inline edit_script side_past_the_bound() {
    constexpr tiles::region_coord next{-1, 0}, west{-2, 0};
    edit_script script{"side past the bound", cover::planted_world({home, next, west}, {cover::grass_on()}), {}};
    catalog_of(script.world).archetypes.push_back(cover::cover_archetype("wall", {62, 16}));
    put_object(next, stored_object("wall", {-30, 10, 0}))(script.world);
    put_object(west, stored_object("wall", {-66, 40, 0}))(script.world);
    for (const std::int32_t side : {63, 62, 100, 62, 100})
        script.edits.push_back({"side " + std::to_string(side), set_side(side), {}, true});
    for (auto* edit : {&script.edits[2], &script.edits[3], &script.edits[4]})
        edit->moves = cover_moves();
    script.edits.push_back({"the far solid goes", drop_object(west), cover_moves()});
    return script;
}

/// A small roof of a neighbour, then an object that another region stores.
inline edit_script roof_and_stray() {
    constexpr tiles::region_coord next{-1, 0}, distant{3, 0};
    edit_script script{
        "a roof on another plane and a stray", cover::planted_world({home, next, distant}, {cover::grass_on()}), {}};
    auto roof = cover::cover_archetype("roof", {9, 9}, tiles::collision_kind::none);
    roof.is_roof = true;
    auto& archetypes = catalog_of(script.world).archetypes;
    archetypes.push_back(std::move(roof));
    archetypes.push_back(cover::cover_archetype("block", {4, 4}));
    add_visit(script, "the roof", next, stored_object("roof", {-5, 20, 1}));
    add_visit(script, "the stray", distant, stored_object("block", {10, 10, 0}));
    // The ring changes in the publication that brings the stray, so it alone hides that the stray goes.
    script.edits.push_back({"a stray and a change of the ring",
                            [=](product_input& world) {
                                raise(next, 0, 100)(world);
                                put_object(distant, stored_object("block", {30, 10, 0}))(world);
                            },
                            cover_moves()});
    script.edits.push_back({"the stray goes alone", drop_object(distant), cover_moves()});
    return script;
}

/// The settings, the catalog, the geometry and the ground of every neighbour that a fade or a normal looks at.
inline edit_script cover_settings() {
    std::vector<tiles::region_coord> regions{home};
    for (const auto& step : neighbours())
        regions.push_back(step.region);
    auto fading = cover::grass_on();
    fading.edge_fade = 2.0F;
    edit_script script{"cover settings", cover::planted_world(regions, {fading}), {}};
    const auto material = [](tiles::material_kind kind) {
        return [=](product_input& world) { catalog_of(world).materials.front().kind = kind; };
    };
    script.edits.push_back({"the soil becomes water", material(tiles::material_kind::water), cover_moves(), true});
    script.edits.push_back({"the water becomes soil", material(tiles::material_kind::ground), cover_moves(), true});
    script.edits.push_back(
        {"density",
         [](product_input& world) { cover::layer_of(world).density.emplace(std::size_t{9}, std::byte{128}); },
         cover_moves()});
    script.edits.push_back({"another layer",
                            [](product_input& world) { world.header.foliage_layers->emplace_back(cover::grass_on(1)); },
                            cover_moves()});
    script.edits.push_back({"tile size", [](product_input& world) { world.header.tile_size = 1.5F; }, cover_moves()});
    std::int16_t height = 100;
    for (const auto& [region, tile, place] : neighbours()) {
        const bool beside = region.rx == 0 || region.rz == 0;
        const auto of = " of " + std::to_string(region.rx) + " " + std::to_string(region.rz);
        script.edits.push_back({"height" + of,
                                [=](product_input& world) {
                                    resident(world, region).planes.front().heights.emplace(region_tiles, height);
                                },
                                {}});
        if (beside)
            script.edits.back().moves = {cover_moves().front()};
        script.edits.push_back({"underlay" + of,
                                [=](product_input& world) { resident(world, region).planes.front().underlay.reset(); },
                                beside ? cover_moves() : std::vector<channel_at>{}});
        height = static_cast<std::int16_t>(height + 50);
    }
    script.edits.push_back({"no layers",
                            [](product_input& world) {
                                world.header.foliage_action = tiles::block_action::clear;
                                world.header.foliage_layers.reset();
                            },
                            cover_moves()});
    return script;
}

[[nodiscard]] inline std::vector<edit_script> cover_edit_scripts() {
    return {long_solids(),         door_of_a_wide_object(), doors_of_negative_size(), clearance_past_the_bound(),
            side_past_the_bound(), roof_and_stray(),        cover_settings()};
}

/// The scripts of every channel.
[[nodiscard]] inline std::vector<edit_script> all_edit_scripts() {
    auto scripts = edit_scripts();
    std::ranges::move(cover_edit_scripts(), std::back_inserter(scripts));
    return scripts;
}

} // namespace khaoz::test::channels
