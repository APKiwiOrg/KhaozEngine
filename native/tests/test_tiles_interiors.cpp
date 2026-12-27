#include "tiles_handover_replay.hpp"
#include "tiles_patch_product_fixture.hpp"
#include "worlddata/tiles/interior_volumes.hpp"

#include "abi/abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "doctest_shared_ptr.hpp"
#include "khaoz/worlddata/tiles_mesh.hpp"
#include "khaoz/worlddata/tiles_read.hpp"
#include "tiles_channel_frames.hpp"
#include "tiles_clearance_fixture.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_ground_checks.hpp"
#include "tiles_interior_steps.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_placement_replay.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_request_cases.hpp"
#include "tiles_walk_fixture.hpp"
#include "tiles_world_replay.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <limits>
#include <map>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

namespace steps = khaoz::test::interiors;

constexpr std::uint32_t collect_interiors = 10, fill_rooms = 11;

struct held_world {
    std::shared_ptr<const version> snapshot;
    std::uint64_t lineage;
};
using held_worlds = std::vector<held_world>;
using mesh_set = std::map<std::u16string, test::mesh_input, std::less<>>;

/// The world of a placement step, then collision, record id and mesh of each archetype.
test::product_input read_interior_world(row_reader& input) {
    auto world = read_placement_world(input);
    if (!world.catalog)
        return world;
    for (auto& archetype : world.catalog->archetypes) {
        archetype.collision = static_cast<collision_kind>(integer(input));
        archetype.id = read_key(input);
        archetype.mesh_ref = read_key(input);
    }
    return world;
}

mesh_set read_meshes(row_reader& input) {
    mesh_set meshes;
    for (auto left = input.count(12); left > 0; --left) {
        const auto key = static_cast<char16_t>(input.word());
        meshes.emplace(std::u16string(1, key), read_mesh(input));
    }
    return meshes;
}

steps::cut_window read_window(row_reader& input) {
    const auto x = single(input), z = single(input), cell_metres = single(input);
    return {{x, z}, cell_metres, integer(input)};
}

std::string_view code_of(steps::finding_kind kind) {
    constexpr std::array<std::string_view, 4> codes{"interior.wall-inner-edge", "interior.diagonal-wall",
                                                    "interior.roof-mesh", "interior.step"};
    return codes.at(static_cast<std::size_t>(kind));
}

channel_text units_of_code(std::string_view code) {
    std::string bytes;
    for (const char letter : code)
        write_little(bytes, static_cast<std::uint16_t>(letter));
    return bytes;
}

template <class Visit> void room_fields(const steps::cut_room& room, const Visit& visit) {
    constexpr std::array<std::string_view, 8> corners{"southwest.x", "southwest.z", "southeast.x", "southeast.z",
                                                      "northeast.x", "northeast.z", "northwest.x", "northwest.z"};
    std::uint32_t id = 103;
    for (const auto& corner : room.outline)
        for (const float metres : {corner.x, corner.z}) {
            visit(id, field_type::f32, corners.at(id - 103), metres);
            ++id;
        }
    visit(111, field_type::f32, "floor_y", room.floor_y);
    visit(112, field_type::f32, "ceiling_y", room.ceiling_y);
    visit(113, field_type::u32, "roof_count", static_cast<std::uint32_t>(room.roofs.size()));
}

template <class Visit>
void roof_fields(const world_matrix& placed, const clearance_samples& samples, const Visit& visit) {
    constexpr std::array<std::string_view, 16> cells{"m11", "m12", "m13", "m14", "m21", "m22", "m23", "m24",
                                                     "m31", "m32", "m33", "m34", "m41", "m42", "m43", "m44"};
    std::uint32_t id = 114;
    for (const auto& row : placed.rows)
        for (const float value : row) {
            visit(id, field_type::f32, cells.at(id - 114), value);
            ++id;
        }
    visit(130, field_type::u32, "sample_count", static_cast<std::uint32_t>(samples.points.size()));
}

template <class Visit>
void finding_fields(const world_interiors& interiors, const steps::finding& found, const Visit& visit) {
    visit(131, field_type::raw_utf16le, "code", units_of_code(code_of(found.kind)));
    visit(132, field_type::i64, "object_id", found.object_id);
    visit(133, field_type::raw_utf16le, "archetype", text_of(interiors.text_utf16le, found.archetype_key));
    visit(134, field_type::i32, "tile.x", found.tile.x);
    visit(135, field_type::i32, "tile.z", found.tile.z);
    visit(136, field_type::i32, "tile.plane", found.tile.plane);
}

std::shared_ptr<const world_interiors> build(const fp::FpScope& scope, const version& world) {
    product_outcome outcome;
    auto interiors =
        build_world_interiors(scope, product_view_of(world, product_need::catalog), world.generation(), outcome);
    REQUIRE_FALSE(outcome.failed());
    REQUIRE((interiors != nullptr));
    CHECK(interiors->generation == world.generation());
    return interiors;
}

/// Asks every world for every window. A window names the meshes that its collection finds.
void answer_windows(const tile_command& step, const held_worlds& worlds, row_reader& input, manifest_frame& rows) {
    std::vector<mesh_set> sets(input.count(4));
    for (auto& set : sets)
        set = read_meshes(input);
    text_table facts(step.input.step, "interiors"), rooms(step.input.step, "rooms"), roofs(step.input.step, "roofs"),
        findings(step.input.step, "findings");
    std::uint32_t answer = 0;
    for (const auto& world : worlds) {
        const auto interiors = build(step.scope, *world.snapshot);
        for (row_reader queries(input.remaining()); !queries.remaining().empty(); ++answer) {
            const auto& meshes = sets.at(queries.word());
            const auto find = [&](std::u16string_view key) -> std::optional<mesh_view> {
                const auto found = meshes.find(key);
                return found == meshes.end() ? std::nullopt : std::optional(found->second.view());
            };
            const auto cut = test::taken(steps::cut_interiors(step.scope, *interiors, read_window(queries), find));
            std::vector<std::uint32_t> assigned;
            for (const auto& room : cut.rooms)
                assigned.insert(assigned.end(), room.roofs.begin(), room.roofs.end());
            answer_rows out(rows, answer);
            out.count(1, cut.rooms.size());
            out.count(2, assigned.size());
            out.count(3, cut.findings.size());
            out.add(facts, [&](const auto& visit) {
                visit(100, field_type::f32, "cell_metres", interiors->cell_metres);
                visit(101, field_type::f32, "base_y", cut.encoding.base_y);
                visit(102, field_type::f32, "step_y", cut.encoding.step_y);
            });
            for (const auto& room : cut.rooms)
                out.add(rooms, [&](const auto& visit) { room_fields(room, visit); });
            for (const auto roof : assigned)
                out.add(roofs, [&](const auto& visit) {
                    roof_fields(interiors->roofs[roof].local_to_world, cut.roofs.at(roof).source->samples, visit);
                });
            for (const auto& found : cut.findings)
                out.add(findings, [&](const auto& visit) { finding_fields(*interiors, found, visit); });
        }
    }
}

/// Tiles that follow each other in x.
struct tile_run {
    tile_column first;
    std::uint32_t length;
};

std::vector<tile_run> runs_of(std::span<const tile_column> tiles) {
    std::vector<tile_run> runs;
    for (const auto tile : tiles)
        if (!runs.empty() && tile.z == runs.back().first.z &&
            std::int64_t{tile.x} == std::int64_t{runs.back().first.x} + runs.back().length)
            ++runs.back().length;
        else
            runs.push_back({tile, 1});
    return runs;
}

void answer_seeds(const tile_command& step, const held_worlds& worlds, row_reader& input, manifest_frame& rows) {
    text_table fills(step.input.step, "fills"), runs(step.input.step, "runs");
    const auto fill = std::make_unique<interior_fill>();
    std::uint32_t answer = 0;
    for (const auto& world : worlds) {
        const version_lease snapshot(world.snapshot);
        for (row_reader queries(input.remaining()); !queries.remaining().empty(); ++answer) {
            const auto x = integer(queries), z = integer(queries), plane = integer(queries);
            region_read_refusal refusal{};
            const auto status = fill_interior(snapshot, world.lineage, {x, z, plane}, *fill, refusal);
            CHECK((status == KHAOZ_OK) == (refusal.reason == region_read_refusal_reason::None));
            const auto found = runs_of(std::span(fill->tiles).first(fill->tile_count));
            answer_rows out(rows, answer);
            out.count(1, found.size());
            out.add(fills, [&](const auto& visit) {
                visit(140, field_type::u32, "reason", static_cast<std::uint32_t>(refusal.reason));
                visit(141, field_type::i32, "key.rx", refusal.offending_key.x);
                visit(142, field_type::i32, "key.rz", refusal.offending_key.z);
                visit(143, field_type::i32, "plane", fill->plane);
                visit(144, field_type::u32, "tile_count", fill->tile_count);
                visit(145, field_type::i32, "bounds.x", fill->bounds.x);
                visit(146, field_type::i32, "bounds.z", fill->bounds.z);
                visit(147, field_type::i32, "bounds.width", fill->bounds.width);
                visit(148, field_type::i32, "bounds.height", fill->bounds.height);
                visit(149, field_type::boolean, "cut_off", flag(fill->cut_off));
            });
            for (const auto& run : found)
                out.add(runs, [&](const auto& visit) {
                    visit(150, field_type::i32, "x", run.first.x);
                    visit(151, field_type::i32, "z", run.first.z);
                    visit(152, field_type::u32, "length", run.length);
                });
        }
    }
}

} // namespace

void replay_interiors(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    const auto operation = input.word();
    REQUIRE((operation == collect_interiors || operation == fill_rooms));
    const bool collects = operation == collect_interiors;
    REQUIRE(inventory_member(step.entry, "operation").string() == (collects ? "collect-interiors" : "fill-interior"));

    replay_handover_versions(
        step, input, 16, collects ? read_interior_world : read_ground_world,
        [&](const replay_versions& versions, row_reader data) {
            held_worlds worlds;
            worlds.reserve(versions.size());
            for (const auto& snapshot : versions)
                worlds.push_back({snapshot, admission_of(*snapshot)->lineage});
            manifest_frame rows;
            (collects ? answer_windows : answer_seeds)(step, worlds, data, rows);
            return rows.encode(step.input.step);
        },
        sink);
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
namespace steps = khaoz::test::interiors;
using khaoz::worlddata::version;
using khaoz::worlddata::version_lease;
using refused = region_read_refusal_reason;
using test::stored_object;
using test::walk::level;
using trace::channel_text;
using trace::little_endian;

constexpr region_coord home{0, 0};
constexpr std::int32_t last_tile = std::numeric_limits<std::int32_t>::max(),
                       first_tile = std::numeric_limits<std::int32_t>::min();
constexpr std::int32_t last_region = 33554431, first_region = -33554432;
constexpr std::size_t region_tiles = 4096;

/// Marks tiles as indoors, by their place in the region.
void put_room(test::region_draft& body, std::size_t plane, const tile_rect& room) {
    test::change_layer(body.planes.at(plane).settings, [&](std::vector<std::uint8_t>& settings) {
        if (settings.empty())
            settings.resize(region_tiles);
        for (std::int32_t z = room.z; z < room.z + room.height; ++z)
            for (std::int32_t x = room.x; x < room.x + room.width; ++x)
                settings.at(test::tile_index(static_cast<std::size_t>(x), static_cast<std::size_t>(z))) =
                    tile_setting::Indoors;
    });
}

region_object placed(std::int64_t id, std::string_view key, tile_coord tile, std::int32_t rotation = 0) {
    auto object = stored_object(std::string(key), tile, rotation);
    object.id = id;
    return object;
}

catalog_archetype listed(std::string_view key, collision_kind collision = collision_kind::none) {
    catalog_archetype row;
    row.key = std::string(key);
    row.id = std::string(key);
    row.source_name = std::string("interiors");
    row.collision = collision;
    return row;
}

catalog_archetype roof(std::string_view key, tile_dimensions size, nullable_manifest_text id,
                       nullable_manifest_text mesh) {
    auto row = listed(key);
    row.is_roof = true;
    row.size_x = size.x;
    row.size_z = size.z;
    row.id = std::move(id);
    row.mesh_ref = std::move(mesh);
    return row;
}

std::shared_ptr<const world_interiors> read_interiors(const version& world, product_outcome& outcome) {
    const khaoz::fp::FpScope scope;
    return build_world_interiors(scope, product_view_of(world, product_need::catalog), 7, outcome);
}

std::shared_ptr<const world_interiors> built(const test::product_input& input) {
    test::product_document document;
    product_outcome outcome;
    auto interiors = read_interiors(*document.publish(input).snapshot, outcome);
    REQUIRE((interiors != nullptr));
    return interiors;
}

std::vector<tile_rectangle> rectangles_of(const world_interiors& interiors) {
    std::vector<tile_rectangle> tiles;
    for (const auto& room : interiors.volumes)
        tiles.push_back(room.tiles);
    return tiles;
}

/// A fill beside the refusal of the same call.
struct fill_answer {
    khaoz_status status = KHAOZ_ERROR_INTERNAL;
    std::unique_ptr<interior_fill> fill = std::make_unique<interior_fill>();
    region_read_refusal refusal{};
};

fill_answer fill_from(const version_lease& snapshot, std::uint64_t lineage, tile_coord seed) {
    fill_answer answer;
    // Rows of an earlier call.
    answer.fill->tile_count = 5;
    answer.fill->bounds = {1, 2, 3, 4};
    answer.fill->cut_off = true;
    answer.refusal = {{}, refused::ReentrantRead, true, tile_key(map_kind)};
    answer.status = fill_interior(snapshot, lineage, seed, *answer.fill, answer.refusal);
    return answer;
}

} // namespace

TEST_SUITE("tiles_interiors") {
    TEST_CASE("RowsNameTheirTilesPlanesRoofsAndTexts") {
        auto body = level(home, 100, {}, 4);
        put_room(body, 0, {10, 10, 4, 3});
        put_room(body, 1, {10, 10, 4, 3});
        put_room(body, 0, {20, 10, 2, 2});
        put_room(body, 1, {30, 9, 2, 1});
        put_room(body, 0, {40, 10, 1, 1});
        body.objects = {placed(7, "slate", {13, 8, 2}, 1), placed(12, "post", {40, 10, 0}),
                        placed(3, "straw", {20, 11, 1}), placed(-4, "slate", {50, 50, 3}, 2),
                        placed(11, "corner", {40, 10, 0}, 2)};
        const auto interiors = built(test::catalog_world(
            {body}, {roof("slate", {4, 2}, std::string("roof-7"), std::string("slate.glb")),
                     roof("straw", {1, 1}, std::nullopt, std::nullopt), listed("post", collision_kind::diagonal),
                     listed("corner", collision_kind::wall_corner)}));
        const auto text = [&](text_range range) { return trace::text_of(interiors->text_utf16le, range); };
        CHECK(interiors->generation == 7);
        CHECK(interiors->cell_metres == 0.25F);

        const std::vector<tile_rectangle> expected{{30, 9, 2, 1}, {10, 10, 4, 3}, {20, 10, 2, 2}};
        REQUIRE((rectangles_of(*interiors) == expected));
        const auto upper = interiors->volumes[0], both = interiors->volumes[1], single = interiors->volumes[2];
        CHECK(upper.lowest_plane == 1);
        CHECK(upper.top_plane == 1);
        CHECK(both.lowest_plane == 0);
        CHECK(both.top_plane == 1);
        CHECK(single.top_plane == 0);
        CHECK((both.sides == tile_sides{10.0F, 14.0F, -13.0F, -10.0F}));
        CHECK(upper.roof_count == 0);
        REQUIRE(both.roof_count == 1);
        REQUIRE(single.roof_count == 1);

        REQUIRE(interiors->roofs.size() == 3);
        CHECK(interiors->roofs[0].object_id == -4);
        const auto& straw = interiors->roofs[interiors->roof_references[single.roof_offset]];
        CHECK(straw.object_id == 3);
        CHECK((text(straw.archetype_key) == channel_text(little_endian(u"straw"))));
        CHECK_FALSE(straw.archetype_id.present);
        CHECK_FALSE(straw.mesh.present);
        const auto& slate = interiors->roofs[interiors->roof_references[both.roof_offset]];
        CHECK(slate.object_id == 7);
        CHECK((text(slate.archetype_key) == channel_text(little_endian(u"slate"))));
        CHECK((text(slate.archetype_id) == channel_text(little_endian(u"roof-7"))));
        CHECK((text(slate.mesh) == channel_text(little_endian(u"slate.glb"))));
        CHECK((slate.anchor_tile == tile_coord{13, 8, 2}));
        CHECK(slate.rotated_size_x == 2);
        CHECK(slate.rotated_size_z == 4);
        CHECK((slate.sides == tile_sides{13.0F, 15.0F, -12.0F, -8.0F}));

        // Both walls take the same tile, so each has a row.
        REQUIRE(interiors->unsafe_walls.size() == 2);
        const auto &corner = interiors->unsafe_walls[0], &post = interiors->unsafe_walls[1];
        CHECK(corner.object_id == 11);
        CHECK((corner.reason == unsafe_wall_reason::InnerEdge));
        CHECK(post.object_id == 12);
        CHECK((post.reason == unsafe_wall_reason::DiagonalWall));
        CHECK((text(post.archetype_key) == channel_text(little_endian(u"post"))));
        CHECK((post.tile == tile_coord{40, 10, 0}));
        CHECK((post.sides == tile_sides{40.0F, 41.0F, -11.0F, -10.0F}));
    }

    TEST_CASE("EqualTextsShareARange") {
        auto body = level(home, 100, {}, 2);
        put_room(body, 0, {10, 10, 1, 1});
        body.objects = {placed(1, "slate", {10, 10, 0}), placed(2, "slate", {20, 10, 1}),
                        placed(3, "tiled", {30, 10, 1}), placed(4, "empty", {40, 10, 1}),
                        placed(5, "bare", {50, 10, 1})};
        // The first one is a wall as well.
        auto slate = roof("slate", {1, 1}, std::string("slate"), std::string("roof.glb"));
        slate.collision = collision_kind::diagonal;
        const auto interiors = built(test::catalog_world(
            {body}, {slate, roof("tiled", {1, 1}, std::u16string(u"slate"), std::string("roof.glb")),
                     roof("empty", {1, 1}, std::string("empty"), std::string{}),
                     roof("bare", {1, 1}, std::string("bare"), std::nullopt)}));
        REQUIRE(interiors->roofs.size() == 5);
        REQUIRE(interiors->unsafe_walls.size() == 1);
        const auto& first = interiors->roofs[0];
        CHECK((interiors->unsafe_walls[0].archetype_key == first.archetype_key));
        CHECK((interiors->roofs[1].archetype_key == first.archetype_key));
        for (const auto& row : interiors->roofs.first(3)) {
            CHECK((row.archetype_id == first.archetype_key));
            CHECK((row.mesh == first.mesh));
        }
        CHECK((interiors->roofs[3].mesh.present && interiors->roofs[3].mesh.length_bytes == 0));
        CHECK_FALSE(interiors->roofs[4].mesh.present);
        CHECK(interiors->text_utf16le.size() == 2 * std::string_view("slateroof.glbtiledemptybare").size());
    }

    TEST_CASE("NothingReachesAcrossTheEndsOfTheWorld") {
        // Each region at an end has its opposite one, so a step that wraps would find it.
        auto east = level({last_region, 0}, 100, {}), west = level({first_region, 0}, 300, {}),
             north = level({0, last_region}, 100, {}), south = level({0, first_region}, 300, {});
        for (const std::int32_t row : {5, 7, 9}) {
            put_room(east, 0, {63, row, 1, 1});
            put_room(west, 0, {0, row, 1, 1});
            put_room(north, 0, {row, 63, 1, 1});
            put_room(south, 0, {row, 0, 1, 1});
        }
        // Each wall has its back to the end of the world.
        constexpr std::int32_t faces_west = 0, faces_north = 1, faces_east = 2, faces_south = 3;
        east.objects = {placed(1, "wall", {last_tile, 7, 0}, faces_west)};
        west.objects = {placed(2, "wall", {first_tile, 9, 0}, faces_east)};
        north.objects = {placed(3, "wall", {7, last_tile, 0}, faces_south)};
        south.objects = {placed(4, "wall", {9, first_tile, 0}, faces_north)};
        const auto interiors =
            built(test::catalog_world({east, west, north, south}, {listed("wall", collision_kind::wall)}));

        std::vector<std::int64_t> walls;
        for (const auto& wall : interiors->unsafe_walls)
            walls.push_back(wall.object_id);
        CHECK((walls == std::vector<std::int64_t>{1, 2, 3, 4}));
        const std::vector<tile_rectangle> expected{{5, first_tile, 1, 1}, {7, first_tile, 1, 1}, {first_tile, 5, 1, 1},
                                                   {last_tile, 5, 1, 1},  {first_tile, 7, 1, 1}, {last_tile, 9, 1, 1},
                                                   {5, last_tile, 1, 1},  {9, last_tile, 1, 1}};
        REQUIRE((rectangles_of(*interiors) == expected));
        constexpr float end = 2147483648.0F;
        CHECK((interiors->volumes[0].sides == tile_sides{5.0F, 6.0F, end, end}));
        CHECK((interiors->volumes[2].sides == tile_sides{-end, -end, -6.0F, -5.0F}));
        CHECK((interiors->volumes[3].sides == tile_sides{end, end, -6.0F, -5.0F}));
        CHECK((interiors->volumes[6].sides == tile_sides{5.0F, 6.0F, -end, -end}));
        CHECK(interiors->volumes[3].floor_y_metres == 1.0F);
    }

    TEST_CASE("TheCornerPastTheLastTileIsTheFirstTile") {
        auto last = level({last_region, last_region}, 100, {}), first = level({first_region, first_region}, -100, {});
        put_room(last, 0, {63, 63, 1, 1});
        const auto interiors = built(test::catalog_world({last, first}));
        REQUIRE(interiors->volumes.size() == 1);
        CHECK(interiors->volumes[0].floor_y_metres == -1.0F);
    }

    TEST_CASE("ABrokenRoomKeepsItsRowAndLeavesTheCut") {
        // Two tiles there round to the same metre.
        constexpr std::int32_t far_region = 2097152, far_tile = far_region * 64 + 5;
        auto sunken = level(home, 1000, {}, 2);
        put_room(sunken, 0, {10, 10, 2, 2});
        put_room(sunken, 0, {20, 10, 2, 2});
        sunken.planes[1].heights.emplace(region_tiles, std::int16_t{1300});
        test::set_tile(sunken.planes[1].heights, test::tile_index(11, 11), -300);
        auto east = level({far_region, 0}, -9000, {}, 2), south = level({0, -far_region}, -9000, {}, 2);
        put_room(east, 0, {5, 10, 1, 1});
        put_room(south, 0, {10, 5, 1, 1});
        const auto interiors = built(test::catalog_world({sunken, east, south}));
        REQUIRE(interiors->volumes.size() == 4);
        const auto &narrow_z = interiors->volumes[0], &deep = interiors->volumes[1], &narrow_x = interiors->volumes[3];
        CHECK(deep.ceiling_y_metres < deep.floor_y_metres);
        CHECK((narrow_x.tiles == tile_rectangle{far_tile, 10, 1, 1}));
        CHECK(narrow_x.sides.west_x == narrow_x.sides.east_x);
        CHECK(narrow_z.sides.north_z == narrow_z.sides.south_z);

        const khaoz::fp::FpScope scope;
        const auto no_mesh = [](std::u16string_view) { return std::optional<mesh_view>{}; };
        const auto cut = test::taken(steps::cut_interiors(scope, *interiors, {{0.0F, -40.0F}, 0.25F, 200}, no_mesh));
        REQUIRE(cut.rooms.size() == 1);
        CHECK((cut.broken == std::vector<std::uint32_t>{0, 1, 3}));
        CHECK(cut.rooms[0].outline[0].x == 20.0F);
        CHECK(cut.encoding.base_y == 10.0F);
        const auto beside =
            test::taken(steps::cut_interiors(scope, *interiors, {{134217728.0F, -40.0F}, 0.25F, 200}, no_mesh));
        CHECK(beside.rooms.empty());
    }

    TEST_CASE("AHeightThatIsNotANumberHasNoEncoding") {
        constexpr float not_a_number = std::numeric_limits<float>::quiet_NaN();
        const khaoz::fp::FpScope scope;
        // Static, because GCC 14 gives the lambda its own copy of a local constexpr array, which the mesh outlives.
        static constexpr std::array<vec3, 3> corners{{{0.0F, 0.0F, 0.0F}, {1.0F, 0.0F, 0.0F}, {0.0F, 0.0F, 1.0F}}};
        static constexpr std::array<std::int32_t, 3> triangle{0, 1, 2};
        const auto encoded = [&](const test::product_input& world) {
            const auto interiors = built(world);
            REQUIRE(interiors->volumes.size() == 2);
            const auto flat = [&](std::u16string_view) { return std::optional(mesh_view{corners, triangle}); };
            return steps::cut_interiors(scope, *interiors, {{0.0F, -40.0F}, 0.25F, 200}, flat).has_value();
        };
        // The broken height comes second, after a room that has an encoding of its own.
        auto body = level(home, 100, {}, 2);
        put_room(body, 0, {10, 10, 2, 2});
        put_room(body, 1, {20, 10, 2, 2});
        auto world = test::catalog_world({body});
        CHECK(encoded(world));
        world.header.plane_height = not_a_number;
        CHECK_FALSE(encoded(world));

        auto covered = level(home, 100, {}, 2);
        put_room(covered, 0, {10, 10, 2, 2});
        put_room(covered, 0, {20, 10, 2, 2});
        covered.objects = {placed(1, "slate", {20, 10, 1})};
        auto slate = roof("slate", {2, 2}, std::string("slate"), std::string("slate.glb"));
        CHECK(encoded(test::catalog_world({covered}, {slate})));
        slate.yaw_offset_degrees = not_a_number;
        CHECK_FALSE(encoded(test::catalog_world({covered}, {slate})));
    }

    TEST_CASE("ARoofKeepsTheMeshThatItWasSampledFrom") {
        auto body = level(home, 100, {}, 2);
        put_room(body, 0, {10, 10, 1, 1});
        body.objects = {placed(1, "slate", {10, 10, 1})};
        const auto interiors =
            built(test::catalog_world({body}, {roof("slate", {1, 1}, std::string("slate"), std::string("slate.glb"))}));
        std::vector<vec3> corners{{0.0F, 0.0F, 0.0F}, {1.0F, 0.0F, 0.0F}, {0.0F, 0.0F, 1.0F}};
        const std::vector<std::int32_t> triangle{0, 1, 2};
        const khaoz::fp::FpScope scope;
        const auto cut = [&] {
            const auto file = [&](std::u16string_view) { return std::optional(mesh_view{corners, triangle}); };
            auto taken = test::taken(steps::cut_interiors(scope, *interiors, {{0.0F, -40.0F}, 0.25F, 200}, file));
            REQUIRE((taken.roofs.size() == 1 && taken.roofs[0].source != nullptr));
            return taken;
        };
        const auto held = cut();
        for (auto& corner : corners)
            corner.y = 2.0F;
        const auto next = cut();
        for (const auto& [roofs, height] : {std::pair(held.roofs, 0.0F), std::pair(next.roofs, 2.0F)}) {
            CAPTURE(height);
            REQUIRE(roofs[0].source->mesh.triangle_count() == 1);
            for (const auto& corner : roofs[0].source->mesh.triangle(0))
                CHECK(corner.y == height);
            REQUIRE_FALSE(roofs[0].source->samples.points.empty());
            for (const auto& point : roofs[0].source->samples.points)
                CHECK(point.y == height);
        }
    }

    TEST_CASE("AFailedReadLeavesNoInteriors") {
        struct fault {
            std::string_view name;
            std::function<void(test::region_draft&)> change;
            khaoz_tiles_outcome_field field;
        };
        const std::vector<fault> faults{
            {"short settings", [](auto& body) { body.planes[1].settings.emplace(region_tiles - 1); },
             KHAOZ_TILES_OUTCOME_FIELD_SETTINGS},
            {"surplus settings", [](auto& body) { body.planes[1].settings.emplace(region_tiles + 1); },
             KHAOZ_TILES_OUTCOME_FIELD_SETTINGS},
            {"a plane less", [](auto& body) { body.planes.pop_back(); }, KHAOZ_TILES_OUTCOME_FIELD_NONE},
            {"short heights under a room", [](auto& body) { body.planes[0].heights.emplace(1); },
             KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS},
            {"short heights under a roof",
             [](auto& body) {
                 body.planes[0].settings.reset();
                 body.planes[1].heights.emplace(1);
                 body.objects = {placed(1, "slate", {5, 5, 1})};
             },
             KHAOZ_TILES_OUTCOME_FIELD_HEIGHTS},
        };
        for (const auto& row : faults) {
            CAPTURE(row.name);
            constexpr region_coord broken{1, 0};
            auto body = level(broken, 100, {}, 2);
            put_room(body, 0, {10, 10, 2, 2});
            row.change(body);
            for (auto& object : body.objects)
                object.x += 64;
            auto world = test::catalog_world({level(home, 100, {}, 2), body},
                                             {roof("slate", {1, 1}, std::string("slate"), std::nullopt)});
            test::product_document document;
            product_outcome outcome;
            CHECK_FALSE(read_interiors(*document.publish_drafted(world).snapshot, outcome));
            CHECK(outcome.failed());
            CHECK(outcome.field == row.field);
            CHECK((outcome.region == std::optional(broken)));
        }
    }

    TEST_CASE("InteriorsOwnTheirRowsAndNoVersion") {
        std::weak_ptr<const version> world;
        std::shared_ptr<const world_interiors> interiors;
        {
            auto body = level(home, 100, {}, 2);
            put_room(body, 0, {10, 10, 2, 2});
            body.objects = {placed(1, "slate", {10, 10, 1}), placed(2, "post", {30, 30, 0})};
            put_room(body, 0, {30, 30, 1, 1});
            test::product_document document;
            const auto published = document.publish(
                test::catalog_world({body}, {roof("slate", {2, 2}, std::string("slate"), std::string("slate.glb")),
                                             listed("post", collision_kind::diagonal)}));
            world = published.snapshot;
            product_outcome outcome;
            interiors = read_interiors(*published.snapshot, outcome);
        }
        CHECK(world.expired());
        REQUIRE(interiors);
        REQUIRE(interiors->volumes.size() == 1);
        CHECK((interiors->volumes[0].tiles == tile_rectangle{10, 10, 2, 2}));
        REQUIRE(interiors->roof_references.size() == 1);
        REQUIRE(interiors->roofs.size() == 1);
        const auto mesh = trace::text_of(interiors->text_utf16le, interiors->roofs[0].mesh);
        CHECK((mesh == channel_text(little_endian(u"slate.glb"))));
        REQUIRE(interiors->unsafe_walls.size() == 1);
        CHECK(interiors->unsafe_walls[0].object_id == 2);
    }

    TEST_CASE("AFillChecksInTheOrderOfTheContract") {
        namespace requests = test::requests;
        struct fill_case {
            std::string_view name;
            test::product_input input;
            refused reason;
            tile_coord seed;
            bool other_lineage = false;
            std::function<void(khaoz::worlddata::document&)> draft = nullptr;
            std::optional<region_coord> key = std::nullopt;
        };
        const auto changed = [](auto change) {
            auto world = requests::asked_world();
            change(world);
            return world;
        };
        // The second plane of a region to the west has no whole settings, and the room of the seed reaches it.
        const auto torn = [](test::product_input& world) {
            world.catalog.reset();
            put_room(requests::body_at(world, requests::place::home), 1, {0, 5, 3, 1});
            requests::body_at(world, requests::place::west).planes[1].settings.emplace(9);
        };
        std::vector<fill_case> cases;
        cases.push_back(
            {"another family", requests::asked_world(), refused::WrongFamily, {5, -5, 9}, true, [](auto& owner) {
                 requests::state_of(owner).family = family::map;
             }});
        cases.push_back({"another lineage",
                         changed([](auto& world) { world.all_residents = false; }),
                         refused::WrongLineage,
                         {5, -5, 9},
                         true});
        cases.push_back({"a part of the residents",
                         changed([](auto& world) { world.all_residents = false; }),
                         refused::IncompleteCoverage,
                         {5, -5, 9}});
        cases.push_back({"past the last plane", changed(torn), refused::AbsentPlane, {-1, 5, 2}});
        cases.push_back({"below the first plane", changed(torn), refused::AbsentPlane, {-1, 5, -1}});
        cases.push_back({"a short layer",
                         changed(torn),
                         refused::ManagedOnlyInputs,
                         {2, 5, 1},
                         false,
                         nullptr,
                         region_coord{-1, 0}});
        for (const auto& row : cases) {
            CAPTURE(row.name);
            test::legacy_product_document document;
            const auto published = document.publish(row.input);
            version_lease snapshot(published.snapshot);
            if (row.draft) {
                std::shared_ptr<khaoz::worlddata::document> writer;
                REQUIRE(khaoz::worlddata::acquire_document(document.token(), writer) == KHAOZ_OK);
                row.draft(*writer);
                snapshot = writer->publish();
            }
            const auto lineage = published.context.expected_lineage + (row.other_lineage ? 1 : 0);
            const auto answer = fill_from(snapshot, lineage, row.seed);
            CHECK(answer.status == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK((answer.refusal.reason == row.reason));
            CHECK(answer.refusal.has_key == row.key.has_value());
            CHECK((answer.refusal.offending_key ==
                   (row.key ? tile_key(region_kind, *row.key) : khaoz::worlddata::block_key{})));
            const auto& request = answer.refusal.request;
            CHECK((request.region == region_of(row.seed.x, row.seed.z)));
            CHECK(request.plane == row.seed.plane);
            CHECK(request.expected_lineage == lineage);
            CHECK(request.mask == 0);
            CHECK(request.expected_binding == 0);
            CHECK(answer.fill->tile_count == 0);
            CHECK((answer.fill->bounds == tile_rectangle{}));
            CHECK_FALSE(answer.fill->cut_off);
        }
        const auto gone = fill_from({}, 1, {0, 0, 0});
        CHECK(gone.status == KHAOZ_ERROR_STALE_HANDLE);
        CHECK((gone.refusal.reason == refused::None));
        CHECK_FALSE(gone.refusal.has_key);
        CHECK(gone.fill->tile_count == 0);
    }

    TEST_CASE("AFillEndsAtTheLastTileOfTheWorld") {
        auto east = level({last_region, 0}, 0, {}), west = level({first_region, 0}, 0, {}),
             north = level({0, last_region}, 0, {}), south = level({0, first_region}, 0, {});
        put_room(east, 0, {62, 5, 2, 1});
        put_room(west, 0, {0, 5, 2, 1});
        put_room(north, 0, {5, 62, 1, 2});
        put_room(south, 0, {5, 0, 1, 2});
        test::product_document document;
        const auto world = document.publish(test::catalog_world({east, west, north, south}));
        const version_lease snapshot(world.snapshot);
        struct end_case {
            tile_coord seed;
            tile_rectangle bounds;
        };
        for (const auto& row : {end_case{{last_tile, 5, 0}, {last_tile - 1, 5, 2, 1}},
                                end_case{{first_tile, 5, 0}, {first_tile, 5, 2, 1}},
                                end_case{{5, last_tile, 0}, {5, last_tile - 1, 1, 2}},
                                end_case{{5, first_tile, 0}, {5, first_tile, 1, 2}}}) {
            CAPTURE(row.seed.x);
            CAPTURE(row.seed.z);
            const auto answer = fill_from(snapshot, world.context.expected_lineage, row.seed);
            CHECK(answer.status == KHAOZ_OK);
            CHECK(answer.fill->tile_count == 2);
            CHECK((answer.fill->bounds == row.bounds));
        }
    }
}
