#pragma once

#include "khaoz/khaoz_tiles.h"
#include "khaoz/worlddata/tiles_read.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_walk_fixture.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/tiles/admission.hpp"

#include <cstddef>
#include <cstdint>
#include <functional>
#include <optional>
#include <string>
#include <utility>
#include <vector>

/// Region requests with the answer that every channel read has to give them, written down by hand.
namespace khaoz::test::requests {

namespace tiles = khaoz::worlddata::tiles;
using refused = tiles::region_read_refusal_reason;

struct region_request {
    std::uint32_t mask;
    refused reason = refused::None;
    std::optional<worlddata::block_key> key = std::nullopt;
    tiles::region_coord region{};
    std::int32_t plane = 0;
    bool other_lineage = false, other_binding = false;
};

struct request_world {
    std::string name;
    product_input input;
    std::vector<region_request> requests;
    /// Changes the version by hand, past the writers.
    std::function<void(worlddata::document&)> draft = nullptr;
};

/// The origin of the last one wraps onto region (0, 0).
inline constexpr tiles::region_coord home{0, 0}, west{-1, 0}, east{1, 0}, south{0, -1}, far_east{4, 0}, unloaded{0, 1},
    nowhere{9, 9}, wrapped{67108864, 0};

constexpr worlddata::block_key body_of(tiles::region_coord region) {
    return tiles::tile_key(tiles::region_kind, region);
}

/// Two planes, five residents and one unloaded region. Every footprint is small, so the lists stay local.
inline product_input asked_world() {
    constexpr std::size_t region_tiles = 4096;
    std::vector<tiles::region_block> residents;
    for (const auto region : {home, west, east, south, far_east}) {
        auto& body = residents.emplace_back(empty_region(region, 2));
        body.planes.front().heights.emplace(region_tiles, std::int16_t{25});
        body.planes.front().underlay.emplace(region_tiles, std::uint16_t{9});
        body.objects.emplace_back(stored_object("oak", {region.rx * 64 + 5, region.rz * 64 + 5, 0}));
    }
    auto world = empty_world(2);
    world.residents = std::move(residents);
    world.catalog = world_catalog();
    world.header.regions.emplace().emplace_back(tiles::manifest_region{unloaded.rx, unloaded.rz, std::string("AbC")});
    return world;
}

/// Residents of asked_world by their place in it.
enum class place : std::uint8_t { home, west, east, south, far_east };

inline tiles::region_block& body_at(product_input& world, place at) {
    return world.residents.at(static_cast<std::size_t>(at));
}

inline tiles::admission& state_of(worlddata::document& owner) {
    return owner.draft<tiles::admission_block>(tiles::tile_key(tiles::admission_kind), worlddata::change_cause::edit)
        .value;
}

[[nodiscard]] inline std::vector<request_world> request_worlds() {
    using namespace tiles::tile_channel;
    constexpr std::uint32_t every = 255, catalog_only = Materials | Archetypes;
    const auto changed = [](auto change) {
        auto world = asked_world();
        change(world);
        return world;
    };
    const auto move_by_hand = [](worlddata::document& owner) {
        auto& body = owner.draft<tiles::region_block>(body_of(far_east), worlddata::change_cause::edit);
        body.objects.front()->x = 10;
    };
    const auto two_bad = [](product_input& world) {
        body_at(world, place::west).objects.emplace_back();
        body_at(world, place::east).planes.front().heights.emplace(4095);
        body_at(world, place::far_east).planes.front().heights.emplace(7);
    };

    std::vector<request_world> worlds;
    worlds.push_back({"whole",
                      asked_world(),
                      {{every},
                       {every, refused::None, {}, far_east, 1},
                       {0, refused::InvalidMask},
                       {256, refused::InvalidMask},
                       {Height | 256U, refused::InvalidMask},
                       {0, refused::InvalidMask, {}, home, 0, true},
                       {Height, refused::WrongLineage, {}, home, 0, true},
                       {Height, refused::WrongLineage, {}, home, 0, true, true},
                       {Height, refused::WrongCatalog, {}, home, 0, false, true},
                       {every, refused::WrongCatalog, {}, home, 2, false, true},
                       {every, refused::AbsentPlane, {}, home, 2},
                       {catalog_only, refused::AbsentPlane, {}, home, -1},
                       {Height, refused::AbsentPlane, {}, nowhere, 2},
                       {Height, refused::MissingTarget, body_of(nowhere), nowhere},
                       {catalog_only, refused::MissingTarget, body_of(nowhere), nowhere, 1},
                       {Ground, refused::MissingTarget, body_of(unloaded), unloaded}}});
    worlds.push_back(
        {"another family",
         asked_world(),
         {{0, refused::InvalidMask}, {every, refused::WrongFamily}, {Height, refused::WrongFamily, {}, home, 0, true}},
         [](worlddata::document& owner) { state_of(owner).family = tiles::family::map; }});
    worlds.push_back({"a part of the residents",
                      changed([](auto& world) { world.all_residents = false; }),
                      {{every, refused::IncompleteCoverage},
                       {Height, refused::WrongLineage, {}, home, 0, true},
                       {Height, refused::IncompleteCoverage, {}, home, 0, false, true}}});
    worlds.push_back({"an uncovered layer beside a moved object",
                      asked_world(),
                      {{Materials, refused::IncompleteCoverage, body_of(east)}},
                      [=](worlddata::document& owner) {
                          state_of(owner).regions.at(body_of(east)).planes.at(1) = 1;
                          move_by_hand(owner);
                      }});
    worlds.push_back(
        {"an object that moved in its body alone",
         asked_world(),
         {{Reach, refused::IncompleteCoverage, tiles::tile_key(tiles::strays_kind)},
          {Materials, refused::IncompleteCoverage, tiles::tile_key(tiles::strays_kind), nowhere, 9, false, true}},
         move_by_hand});
    worlds.push_back({"an order that names a region twice",
                      asked_world(),
                      {{Reach, refused::IncompleteCoverage, tiles::tile_key(tiles::order_kind)},
                       {Materials, refused::IncompleteCoverage, tiles::tile_key(tiles::order_kind), far_east}},
                      [](worlddata::document& owner) {
                          auto& order = owner
                                            .draft<tiles::tile_block<std::vector<tiles::region_coord>>>(
                                                tiles::tile_key(tiles::order_kind), worlddata::change_cause::edit)
                                            .value;
                          order.back() = order.front();
                      }});
    worlds.push_back({"a body that names another region",
                      asked_world(),
                      {{Walk | Objects, refused::IncompleteCoverage, body_of(home)},
                       {Height, refused::IncompleteCoverage, body_of(home), east}},
                      [](worlddata::document& owner) {
                          auto& body = owner.draft<tiles::region_block>(body_of(home), worlddata::change_cause::edit);
                          body.coord = far_east;
                          body.objects.front()->x = far_east.rx * 64 + 10;
                      }});
    worlds.push_back({"an unloaded region without its entry",
                      asked_world(),
                      {{Height, refused::IncompleteCoverage, tiles::tile_key(tiles::source_kind, unloaded)}},
                      [](worlddata::document& owner) { state_of(owner).regions.erase(body_of(unloaded)); }});
    worlds.push_back({"an unloaded region with a second entry",
                      asked_world(),
                      {{Height, refused::IncompleteCoverage, tiles::tile_key(tiles::admission_kind)},
                       {Materials, refused::IncompleteCoverage, tiles::tile_key(tiles::admission_kind), far_east}},
                      [](worlddata::document& owner) {
                          auto& entries = state_of(owner).regions;
                          auto second = body_of(unloaded);
                          second.index = 1;
                          entries.emplace(second, entries.at(body_of(unloaded)));
                      }});
    worlds.push_back({"no catalog",
                      changed([](auto& world) { world.catalog.reset(); }),
                      {{Height, refused::WrongCatalog}, {Materials, refused::WrongCatalog, {}, nowhere, 5}}});
    worlds.push_back({"short heights in one region",
                      changed([](auto& world) { body_at(world, place::home).planes.front().heights.emplace(4095); }),
                      {{Height, refused::ManagedOnlyInputs, body_of(home)},
                       {Ground, refused::ManagedOnlyInputs, body_of(home)},
                       {Water, refused::ManagedOnlyInputs, body_of(home)},
                       {Walk, refused::ManagedOnlyInputs, body_of(home)},
                       {Objects, refused::ManagedOnlyInputs, body_of(home)},
                       {Height | catalog_only, refused::ManagedOnlyInputs, body_of(home)},
                       // The upper plane rests on the heights of plane zero.
                       {Height, refused::ManagedOnlyInputs, body_of(home), home, 1},
                       {Reach | catalog_only},
                       {Height, refused::ManagedOnlyInputs, body_of(home), west},
                       {Water, refused::ManagedOnlyInputs, body_of(home), west},
                       {Water, refused::ManagedOnlyInputs, body_of(home), south},
                       {Water, refused::None, {}, east},
                       {every, refused::None, {}, far_east},
                       {Height, refused::MissingTarget, body_of(unloaded), unloaded}}});
    worlds.push_back({"a short overlay",
                      changed([](auto& world) { body_at(world, place::home).planes.front().overlay.emplace(1); }),
                      {{Ground, refused::ManagedOnlyInputs, body_of(home)},
                       {every & ~Ground},
                       {every, refused::ManagedOnlyInputs, body_of(home)},
                       {Ground, refused::None, {}, home, 1},
                       {Ground, refused::ManagedOnlyInputs, body_of(home), east}}});
    worlds.push_back({"short ground layers in a neighbour",
                      changed([](auto& world) {
                          body_at(world, place::east).planes.front().underlay.emplace(10);
                          body_at(world, place::west).planes.front().settings.emplace();
                          body_at(world, place::far_east).planes.front().overlay_rotation.emplace(9);
                          body_at(world, place::far_east).planes.back().overlay_shape.emplace(9);
                      }),
                      {{Water, refused::ManagedOnlyInputs, body_of(east)},
                       {Water, refused::ManagedOnlyInputs, body_of(west), west},
                       {Water, refused::ManagedOnlyInputs, body_of(west), south},
                       {Water, refused::None, {}, far_east},
                       {Ground, refused::ManagedOnlyInputs, body_of(west)},
                       {Ground, refused::ManagedOnlyInputs, body_of(west), south},
                       {Ground, refused::ManagedOnlyInputs, body_of(far_east), far_east},
                       {Ground, refused::ManagedOnlyInputs, body_of(far_east), far_east, 1},
                       {every & ~(Ground | Water)}}});
    worlds.push_back({"short heights under a wrapped origin",
                      changed([=](auto& world) {
                          auto& body = world.residents.emplace_back(empty_region(wrapped, 2));
                          body.planes.front().heights.emplace(9);
                      }),
                      {{Height, refused::ManagedOnlyInputs, body_of(wrapped), wrapped},
                       {Water, refused::ManagedOnlyInputs, body_of(wrapped), wrapped},
                       {Reach | catalog_only, refused::None, {}, wrapped},
                       {every}}});
    worlds.push_back({"a null slot",
                      changed([](auto& world) { body_at(world, place::home).objects.emplace_back(); }),
                      {{Walk, refused::ManagedOnlyInputs, body_of(home)},
                       {Objects, refused::ManagedOnlyInputs, body_of(home)},
                       {Reach, refused::ManagedOnlyInputs, body_of(home), home, 1},
                       {Height | Ground | Water | catalog_only},
                       {Walk | Objects, refused::None, {}, east},
                       {Reach, refused::ManagedOnlyInputs, body_of(home), east},
                       {every, refused::None, {}, far_east}}});
    worlds.push_back({"two bad neighbours",
                      changed(two_bad),
                      {{Height, refused::ManagedOnlyInputs, body_of(east)},
                       {Reach, refused::ManagedOnlyInputs, body_of(west)},
                       {Height | Reach, refused::ManagedOnlyInputs, body_of(west)},
                       {Walk, refused::ManagedOnlyInputs, body_of(east)},
                       {Walk, refused::ManagedOnlyInputs, body_of(far_east), far_east},
                       {Reach, refused::None, {}, far_east}}});
    worlds.push_back({"two bad neighbours in a wide world",
                      changed([=](auto& world) {
                          two_bad(world);
                          auto rows = world_catalog();
                          rows.archetypes.push_back(walk::walkable("hall", {121, 1}, {}));
                          world.catalog = std::move(rows);
                      }),
                      {{Height, refused::ManagedOnlyInputs, body_of(far_east), far_east},
                       {Walk, refused::ManagedOnlyInputs, body_of(east), far_east},
                       {Objects, refused::ManagedOnlyInputs, body_of(east), far_east},
                       {Reach, refused::ManagedOnlyInputs, body_of(west), far_east},
                       {every, refused::ManagedOnlyInputs, body_of(west), far_east}}});
    worlds.push_back({"a plane that no region holds",
                      changed([](auto& world) { world.header.plane_count = 3; }),
                      {{every, refused::None, {}, home, 1},
                       {catalog_only, refused::None, {}, home, 2},
                       {Height, refused::ManagedOnlyInputs, body_of(west), home, 2},
                       {Water, refused::ManagedOnlyInputs, body_of(home), home, 2},
                       {Reach, refused::ManagedOnlyInputs, body_of(west), home, 2},
                       {Height, refused::ManagedOnlyInputs, body_of(far_east), far_east, 2}}});
    return worlds;
}

} // namespace khaoz::test::requests
