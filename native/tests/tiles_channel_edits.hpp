#pragma once

#include "tiles_channel_rows.hpp"
#include "tiles_cover_fixture.hpp"
#include "tiles_ground_checks.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_walk_fixture.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <memory>
#include <optional>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

/// Worlds and the edits that move the rows of a channel from another region, from far away or from the other end of the
/// coordinate range.
namespace khaoz::test::channels {

/// One change to a world, published as one version.
struct world_edit {
    std::string name;
    std::function<void(product_input&)> change;
    /// Rows that have to differ after it, or the edit would prove nothing.
    std::vector<channel_at> moves;
    /// Selects the catalog again. Any other edit keeps the block, which would hide a region missing from a list.
    bool selects_catalog = false;
};

struct edit_script {
    std::string name;
    product_input world;
    std::vector<world_edit> edits;
};

inline constexpr tiles::region_coord home{0, 0};
inline constexpr std::size_t region_tiles = 4096;
inline constexpr std::uint16_t water_key = 4, soil_key = 9;

inline tiles::region_block& resident(product_input& world, tiles::region_coord region) {
    const auto found = std::ranges::find(world.residents, region, &tiles::region_block::coord);
    REQUIRE(found != world.residents.end());
    return *found;
}

template <class T> void set_tile(std::optional<std::vector<T>>& layer, std::size_t tile, T value) {
    if (!layer)
        layer.emplace(region_tiles, T{});
    layer->at(tile) = value;
}

inline auto raise(tiles::region_coord region, std::size_t tile, std::int16_t height_cm) {
    return [=](product_input& world) { set_tile(resident(world, region).planes.front().heights, tile, height_cm); };
}

inline auto put_object(tiles::region_coord region, const tiles::region_object& object) {
    return [region, placed = object](product_input& world) { resident(world, region).objects.emplace_back(placed); };
}

inline auto drop_object(tiles::region_coord region) {
    return [=](product_input& world) { resident(world, region).objects.pop_back(); };
}

/// Regions with two planes, each with ground, a pool, an object and grass of its own, and a room on the first one. One
/// publication brings them all, so only a key can tell their products apart.
inline product_input keyed_world(const std::vector<tiles::region_coord>& regions) {
    auto world = empty_world(2);
    world.catalog = world_catalog();
    world.header.foliage_action = tiles::block_action::replace;
    world.header.foliage_layers.emplace() = {cover::grass_on(), cover::grass_on(1)};
    std::size_t place = 1;
    for (const auto region : regions) {
        auto& body = world.residents.emplace_back(empty_region(region, 2));
        for (const std::int32_t plane : {0, 1}) {
            auto& ground = body.planes.at(static_cast<std::size_t>(plane));
            ground.heights.emplace(region_tiles, static_cast<std::int16_t>(100 * place));
            ground.underlay.emplace(region_tiles, soil_key);
            ground.underlay->at(tile_index(place, 5)) = water_key;
            const auto x = tiles::wrap_multiply(region.rx, tiles::region_edge) + static_cast<std::int32_t>(3 * place);
            body.objects.emplace_back(stored_object("oak", {x, region.rz * tiles::region_edge + 9, plane}));
            ++place;
        }
        body.planes.front().settings.emplace(region_tiles)[tile_index(place, 7)] = tiles::tile_setting::Indoors;
    }
    return world;
}

/// A deck half a metre deep on each side of its anchor.
inline tiles::catalog_surface strip(float west, float east) { return {0.5F, west, east, -0.5F, 0.5F}; }

/// Empty regions, an archetype "deck" and the materials of world_catalog.
inline product_input deck_world(const std::vector<tiles::region_coord>& regions, tiles::tile_dimensions size,
                                const tiles::catalog_surface& surface) {
    auto world = empty_world();
    for (const auto region : regions)
        world.residents.push_back(empty_region(region));
    world.catalog = world_catalog();
    world.catalog->archetypes.push_back(walk::walkable("deck", size, walk::slots{surface}));
    return world;
}

inline tiles::catalog_data& catalog_of(product_input& world) {
    if (!world.catalog)
        throw std::logic_error("This world has no catalog");
    return *world.catalog;
}

/// Adds the deck and takes it away again. Both have to move Reach of region (0, 0).
inline std::vector<world_edit> deck_comes_and_goes(tiles::region_coord source, tiles::tile_coord tile) {
    const std::vector<channel_at> moves{{tiles::tile_channel::Reach, home}};
    return {{"the deck appears", put_object(source, stored_object("deck", tile)), moves},
            {"the deck goes", drop_object(source), moves}};
}

/// The step from the middle region to a neighbour, and the neighbour's tile that is closest to it.
struct neighbour_step {
    tiles::region_coord region;
    std::size_t tile;
    tiles::tile_coord place;
};

inline std::vector<neighbour_step> neighbours() {
    std::vector<neighbour_step> steps;
    for (const std::int32_t rz : {-1, 0, 1})
        for (const std::int32_t rx : {-1, 0, 1})
            if (rx != 0 || rz != 0) {
                const std::int32_t x = rx < 0 ? 63 : 0, z = rz < 0 ? 63 : 0;
                steps.push_back({{rx, rz},
                                 tile_index(static_cast<std::size_t>(x), static_cast<std::size_t>(z)),
                                 {rx * 64 + x, rz * 64 + z, 0}});
            }
    return steps;
}

/// Nine level regions, with three pools and one object in the middle that look at the neighbours.
inline product_input nine_regions(std::size_t planes) {
    auto world = empty_world(static_cast<std::int32_t>(planes));
    world.catalog = world_catalog();
    auto& archetypes = world.catalog->archetypes;
    std::int16_t height = 100;
    for (const std::int32_t rz : {-1, 0, 1})
        for (const std::int32_t rx : {-1, 0, 1}) {
            auto& body = world.residents.emplace_back(empty_region({rx, rz}, planes));
            body.planes.front().heights.emplace(region_tiles, height);
            height = static_cast<std::int16_t>(height + 10);
            for (auto& plane : body.planes)
                plane.underlay.emplace(region_tiles, soil_key);
        }
    auto& middle = resident(world, home);
    for (auto& plane : middle.planes)
        for (const auto pool : {tile_index(0, 63), tile_index(63, 0), tile_index(63, 63)})
            set_tile(plane.underlay, pool, water_key);
    // An odd side puts the anchor half a tile past the seam, an even one on the corner itself.
    for (const auto& [region, tile, place] : neighbours()) {
        const auto side = [&](std::int32_t axis, std::int32_t other) {
            return axis == 0 ? 1 : axis * (other == 0 ? 1 : 2);
        };
        const tiles::tile_dimensions size{side(region.rx, region.rz), side(region.rz, region.rx)};
        const auto name = "to " + std::to_string(region.rx) + " " + std::to_string(region.rz);
        archetypes.push_back(walk::walkable(name, size, walk::slots{strip(-0.5F, 0.5F)}));
        middle.objects.emplace_back(stored_object(name, {region.rx > 0 ? 63 : 0, region.rz > 0 ? 63 : 0, 0}));
    }
    archetypes.push_back(
        walk::walkable("deck", {1, 1}, walk::slots{tiles::catalog_surface{0.5F, -3.0F, 3.0F, -3.0F, 3.0F}}));
    return world;
}

/// Every layer of every neighbour at the seam, a deck over each seam, then the geometry and the catalog.
inline edit_script seams() {
    using namespace tiles::tile_channel;
    constexpr std::uint8_t no_draw = tiles::tile_setting::NoDraw;
    edit_script script{"seams", nine_regions(2), {}};
    std::int16_t height = 1000;
    std::int32_t plane = 0;
    for (const auto& [region, tile, place] : neighbours()) {
        const auto of = " of " + std::to_string(region.rx) + " " + std::to_string(region.rz);
        std::vector<channel_at> moves{{Height, home, 0}, {Height, home, 1}, {Ground, home, 0},
                                      {Ground, home, 1}, {Walk, home},      {Objects, home}};
        if (region.rx >= 0 && region.rz >= 0)
            moves.insert(moves.end(), {{Water, home, 0}, {Water, home, 1}});
        script.edits.push_back({"height" + of, raise(region, tile, height), moves});
        height = static_cast<std::int16_t>(height + 100);

        // The other layers take turns on the two planes.
        const auto lay = [&](std::string_view name, auto layer, auto value) {
            script.edits.push_back({std::string(name) + of,
                                    [=](product_input& world) {
                                        auto& body = resident(world, region);
                                        set_tile(body.planes.at(static_cast<std::size_t>(plane)).*layer, tile, value);
                                    },
                                    {{Ground, home, plane}}});
            plane = 1 - plane;
        };
        lay("underlay", &tiles::region_plane::underlay, water_key);
        lay("overlay", &tiles::region_plane::overlay, soil_key);
        lay("shape", &tiles::region_plane::overlay_shape, tiles::tile_cut::DiagonalHalf);
        lay("rotation", &tiles::region_plane::overlay_rotation, std::uint8_t{1});
        lay("settings", &tiles::region_plane::settings, no_draw);
        for (auto& edit : deck_comes_and_goes(region, place))
            script.edits.push_back(std::move(edit));
    }
    script.edits.push_back({"plane height",
                            [](product_input& world) { world.header.plane_height = 4.0F; },
                            {{Height, home, 1}, {Ground, home, 1}, {Water, home, 1}}});
    script.edits.push_back({"tile size",
                            [](product_input& world) { world.header.tile_size = 2.0F; },
                            {{Height, home}, {Ground, home}, {Walk, home}, {Objects, home}, {description}}});
    script.edits.push_back(
        {"footprint",
         [](product_input& world) {
             auto& rows = catalog_of(world).archetypes;
             std::ranges::find(rows, tiles::manifest_text("to 1 1"), &tiles::catalog_archetype::key)->size_x = 4;
         },
         {{Archetypes, home}, {Walk, home}, {Objects, home}},
         true});
    script.edits.push_back(
        {"material kind",
         [](product_input& world) {
             std::ranges::find(catalog_of(world).materials, water_key, &tiles::catalog_material::key)->kind =
                 tiles::material_kind::ground;
         },
         {{Materials, home}, {Water, home}},
         true});
    return script;
}

/// Every neighbour unloads, disappears, is known again, loads, and is then deleted and restored.
inline edit_script residency() {
    using namespace tiles::tile_channel;
    edit_script script{"residency", nine_regions(1), {}};
    for (const auto& [region, tile, place] : neighbours()) {
        const auto body = std::make_shared<const tiles::region_block>(resident(script.world, region));
        const auto of = " " + std::to_string(region.rx) + " " + std::to_string(region.rz);
        const auto leave = [=](product_input& world) {
            std::erase_if(world.residents, [&](const auto& row) { return row.coord == region; });
        };
        const auto enter = [=](product_input& world) { world.residents.push_back(*body); };
        const auto know = [=](product_input& world) {
            world.header.regions.emplace().emplace_back(
                tiles::manifest_region{region.rx, region.rz, std::string("AbC")});
        };
        const auto forget = [](product_input& world) { world.header.regions.emplace(); };
        const std::vector<channel_at> membership{{Height, home}, {description}};
        std::vector<channel_at> bodies{{Height, home}, {Ground, home}, {Walk, home}, {Objects, home}, {description}};
        if (region.rx >= 0 && region.rz >= 0)
            bodies.push_back({Water, home});
        script.edits.push_back({"unload" + of,
                                [=](product_input& world) {
                                    leave(world);
                                    know(world);
                                },
                                bodies});
        script.edits.push_back({"disappear" + of, forget, membership});
        script.edits.push_back({"appear" + of, know, membership});
        script.edits.push_back({"load" + of,
                                [=](product_input& world) {
                                    forget(world);
                                    enter(world);
                                },
                                bodies});
        script.edits.push_back({"delete" + of, leave, bodies});
        script.edits.push_back({"restore" + of, enter, bodies});
    }
    return script;
}

/// Row 21103. Only the northwest region sets the rim of this pool, because the north one is absent.
inline edit_script lone_pool() {
    constexpr tiles::region_coord pool{3, 0}, northwest{2, 1};
    edit_script script{"lone pool", empty_world(), {}};
    script.world.catalog = world_catalog();
    for (const auto region : {pool, northwest})
        script.world.residents.push_back(walk::level(region, 100, {}));
    set_tile(resident(script.world, pool).planes.front().underlay, tile_index(0, 63), water_key);
    script.edits.push_back({"rim", raise(northwest, tile_index(63, 0), 180), {{tiles::tile_channel::Water, pool}}});
    return script;
}

/// The anchor rounds into the absent region before its own and falls back to the one before that.
inline edit_script far_anchor() {
    constexpr tiles::region_coord source{16777217, 0}, sampled{16777215, 0};
    std::vector<tiles::region_coord> regions{source, sampled};
    for (std::int32_t rx = 0; rx < 8; ++rx)
        regions.push_back({rx, 5});
    edit_script script{"far anchor", deck_world(regions, {1, 1}, walk::deck(0.5F)), {}};
    put_object(source, stored_object("deck", {1073741888, 10, 0}))(script.world);
    script.edits.push_back({"height",
                            raise(sampled, tile_index(63, 10), 100),
                            {{tiles::tile_channel::Walk, source}, {tiles::tile_channel::Objects, source}}});
    return script;
}

/// Row 21104. The corner past the last tile of the world is the first tile at its other end.
inline edit_script both_ends() {
    constexpr tiles::region_coord last{33554431, 33554431}, first{-33554432, -33554432};
    edit_script script{"both ends", empty_world(), {}};
    script.world.catalog = world_catalog();
    for (const auto region : {last, first})
        script.world.residents.push_back(walk::level(region, 10, {}));
    set_tile(resident(script.world, last).planes.front().underlay, tile_index(63, 63), water_key);
    raise(first, 0, 300)(script.world);
    script.edits.push_back(
        {"height", raise(first, 0, 400), {{tiles::tile_channel::Water, last}, {tiles::tile_channel::Ground, last}}});
    return script;
}

/// The north region is absent, so the corner on its seam steps west over the end of the world.
inline edit_script west_over_the_end() {
    constexpr tiles::region_coord least{-33554432, 0}, beyond{33554431, 1};
    edit_script script{"west over the end", deck_world({least, beyond}, {1, 1}, walk::deck(0.5F)), {}};
    script.edits.push_back({"height", raise(beyond, tile_index(63, 0), 100), {{tiles::tile_channel::Height, least}}});
    return script;
}

/// Ten residents. The footprint runs 256 tiles west, so its small deck lies two regions from its object.
inline edit_script wide_footprint() {
    std::vector<tiles::region_coord> regions{home, {2, 0}};
    for (std::int32_t rx = 0; rx < 8; ++rx)
        regions.push_back({rx, 5});
    return {"wide footprint", deck_world(regions, {-256, 1}, strip(-0.5F, 0.5F)),
            deck_comes_and_goes({2, 0}, {138, 10, 0})};
}

/// The anchor stands more than 4,096 tiles east of the region that the deck ends in.
inline edit_script long_deck() {
    return {"long deck", deck_world({home, {78, 0}}, {1, 1}, strip(-5000.0F, 0.0F)),
            deck_comes_and_goes({78, 0}, {4992, 10, 0})};
}

/// The origin of the second region wraps onto the first one, so an object in it stands in region (0, 0).
inline edit_script wrapped_origin() {
    constexpr tiles::region_coord wrapped{67108864, 0};
    edit_script script{"wrapped origin", deck_world({home, wrapped}, {1, 1}, walk::deck(0.5F)),
                       deck_comes_and_goes(wrapped, {10, 10, 0})};
    script.edits.push_back({"underlay",
                            [](product_input& world) {
                                set_tile(resident(world, home).planes.front().underlay, tile_index(5, 5), water_key);
                            },
                            {{tiles::tile_channel::Water, wrapped}, {tiles::tile_channel::Ground, wrapped}}});
    script.edits.push_back({"height",
                            raise(home, tile_index(5, 5), 100),
                            {{tiles::tile_channel::Water, wrapped}, {tiles::tile_channel::Height, wrapped}}});
    return script;
}

/// A side of 120 tiles is inside the bound and one of 121 is not. The anchor stands in the next region either way.
inline edit_script side_at_the_bound() {
    using namespace tiles::tile_channel;
    constexpr tiles::region_coord next{1, 0};
    edit_script script{"side at the bound", deck_world({home, next}, {120, 1}, strip(-0.5F, 0.5F)), {}};
    put_object(home, stored_object("deck", {63, 10, 0}))(script.world);
    std::int16_t height = 100;
    for (const std::int32_t side : {121, 120, 121}) {
        script.edits.push_back({"height before " + std::to_string(side),
                                raise(next, tile_index(59, 10), height),
                                {{Walk, home}, {Objects, home}}});
        height = static_cast<std::int16_t>(height + 100);
        script.edits.push_back({"side " + std::to_string(side),
                                [side](product_input& world) { catalog_of(world).archetypes.back().size_x = side; },
                                {{Walk, home}, {Objects, home}, {Archetypes, home}},
                                true});
    }
    return script;
}

/// With half a tile of footprint a radius of 61 tiles is inside the bound, and 62 tiles are not.
inline edit_script radius_at_the_bound() {
    constexpr tiles::region_coord next{1, 0};
    constexpr channel_at reach{tiles::tile_channel::Reach, home};
    const auto deck = stored_object("deck", {124, 10, 0});
    edit_script script{"radius at the bound", deck_world({home, next}, {1, 1}, strip(-60.0F, 0.0F)), {}};
    put_object(next, deck)(script.world);
    for (const std::int32_t length : {61, 60, 61})
        script.edits.push_back({"length " + std::to_string(length),
                                [length](product_input& world) {
                                    catalog_of(world).archetypes.back().walk_surfaces =
                                        walk::slots{strip(-static_cast<float>(length), 0.0F)};
                                },
                                {reach},
                                true});
    script.edits.push_back({"the deck goes", drop_object(next), {reach}});
    script.edits.push_back({"the deck returns", put_object(next, deck), {reach}});
    script.edits.push_back({"tile size", [](product_input& world) { world.header.tile_size = 2.0F; }, {reach}});
    return script;
}

/// While the object is away, its anchor samples region (0, 0) and its deck lies there.
inline edit_script stray_returns() {
    using namespace tiles::tile_channel;
    constexpr tiles::region_coord source{3, 0};
    const auto move_to = [=](std::int32_t x) {
        return [=](product_input& world) { resident(world, source).objects.back()->x = x; };
    };
    edit_script script{"stray returns", deck_world({home, source}, {1, 1}, walk::deck(0.5F)), {}};
    put_object(source, stored_object("deck", {200, 10, 0}))(script.world);
    script.edits.push_back({"leave", move_to(10), {{Reach, home}, {Walk, source}, {Objects, source}}});
    script.edits.push_back({"height", raise(home, tile_index(10, 10), 100), {{Walk, source}, {Objects, source}}});
    script.edits.push_back({"return", move_to(200), {{Reach, home}, {Walk, source}, {Objects, source}}});
    return script;
}

/// The near region changes in the publication that brings the stray, so the ring alone hides that it goes.
inline edit_script stray_beside_a_near_change() {
    constexpr tiles::region_coord near_region{1, 0}, source{5, 0};
    const std::vector<channel_at> moves{{tiles::tile_channel::Reach, home}};
    edit_script script{
        "stray beside a near change", deck_world({home, near_region, source}, {1, 1}, walk::deck(0.5F)), {}};
    script.edits.push_back({"both",
                            [=](product_input& world) {
                                raise(near_region, 0, 100)(world);
                                put_object(source, stored_object("deck", {10, 10, 0}))(world);
                            },
                            moves});
    script.edits.push_back({"the stray goes", drop_object(source), moves});
    return script;
}

/// Three regions with a room each and two roofs of the same id. Each edit changes one block of the stamp, but a region
/// that goes also changes the order.
inline edit_script rooms_and_roofs() {
    using room_edit = std::function<void(product_input&)>;
    constexpr tiles::region_coord east{1, 0}, west{-1, 0};
    constexpr std::uint8_t indoors = tiles::tile_setting::Indoors;
    const std::vector<channel_at> moves{{interiors}};
    edit_script script{"rooms and roofs", empty_world(2), {}};
    for (const auto region : {home, east, west}) {
        auto& body = script.world.residents.emplace_back(walk::level(region, 100, {}, 2));
        set_tile(body.planes.front().settings, tile_index(10, 10), indoors);
        set_tile(body.planes.back().settings, tile_index(20, 10), indoors);
        const auto x = region.rx * tiles::region_edge + 10;
        body.objects = {stored_object("slate", {x, 10, 1}), stored_object("straw", {x, 10, 1}, 1)};
    }
    auto& rows = script.world.catalog.emplace().archetypes;
    for (const auto* key : {"slate", "straw"})
        rows.push_back(walk::walkable(key, {1, 1}, {}));
    for (auto& row : rows)
        row.is_roof = true;
    const auto add = [&](std::string name, room_edit change, bool selects_catalog = false) {
        script.edits.push_back({std::move(name), std::move(change), moves, selects_catalog});
    };
    add("plane height", [](product_input& world) { world.header.plane_height = 4.0F; });
    add("tile size", [](product_input& world) { world.header.tile_size = 2.0F; });
    add("order of the objects", [](product_input& world) { std::ranges::reverse(resident(world, home).objects); });
    add("order of the regions", [](product_input& world) { std::ranges::reverse(world.residents); });
    add("settings", [=](product_input& world) {
        set_tile(resident(world, home).planes.front().settings, tile_index(11, 10), indoors);
    });
    add("roof", [](product_input& world) { catalog_of(world).archetypes.front().is_roof = false; }, true);
    add("a region goes", [=](product_input& world) {
        std::erase_if(world.residents, [=](const auto& row) { return row.coord == east; });
    });
    return script;
}

/// One tile of footprint and a deck of 66 tiles. The region that it touches is two regions from its object.
inline product_input small_footprint_world() { return deck_world({home, {2, 0}}, {1, 1}, strip(-66.0F, 0.0F)); }
inline constexpr tiles::surface_source small_footprint_deck{{2, 0}, 0, 0, 0};
inline auto small_footprint_edit() { return put_object({2, 0}, stored_object("deck", {128, 10, 0})); }

[[nodiscard]] inline std::vector<edit_script> edit_scripts() {
    return {seams(),
            residency(),
            lone_pool(),
            far_anchor(),
            both_ends(),
            west_over_the_end(),
            wide_footprint(),
            long_deck(),
            wrapped_origin(),
            side_at_the_bound(),
            radius_at_the_bound(),
            stray_returns(),
            stray_beside_a_near_change(),
            rooms_and_roofs()};
}

} // namespace khaoz::test::channels
