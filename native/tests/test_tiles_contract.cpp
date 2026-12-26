#include "common/fp_scope.hpp"
#include "doctest_shared_ptr.hpp"
#include "khaoz/worlddata/read.hpp"
#include "khaoz/worlddata/terrain_read.hpp"
#include "khaoz/worlddata/tiles_read.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <limits>
#include <memory>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <tuple>
#include <type_traits>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

using read_signature = khaoz_status(tile_product_cache&, const version_lease&, region_read_request,
                                    tile_region_products&, region_read_refusal&) noexcept;
using generations_signature = khaoz_status(const version_lease&, region_read_request, region_generations&,
                                           region_read_refusal&) noexcept;
using description_signature = khaoz_status(tile_product_cache&, const version_lease&, uint64_t,
                                           std::shared_ptr<const world_description>&, region_read_refusal&) noexcept;
using retire_signature = void (tile_product_cache::*)(region_coord, int32_t, uint32_t) noexcept;
using split_signature = bool(corner_heights_cm, cell_cut) noexcept;
using triangulate_signature = uint32_t(cell_cut, bool, std::span<lattice_triangle, 4>) noexcept;
using position_signature = vec3(const khaoz::fp::FpScope&, const version&, tile_coord, lattice_point, tile_origin);
using placement_signature = object_placement(const khaoz::fp::FpScope&, const version&, std::u16string_view, tile_coord,
                                             int32_t, tile_origin);
static_assert(std::is_same_v<decltype(read_region_products), read_signature>);
static_assert(std::is_same_v<decltype(read_region_generations), generations_signature>);
static_assert(std::is_same_v<decltype(read_world_description), description_signature>);
static_assert(std::is_same_v<decltype(&tile_product_cache::retire), retire_signature>);
static_assert(std::is_same_v<decltype(split_sw_ne), split_signature>);
static_assert(std::is_same_v<decltype(triangulate), triangulate_signature>);
static_assert(std::is_same_v<decltype(lattice_position), position_signature>);
static_assert(std::is_same_v<decltype(place_object), placement_signature>);
static_assert(tile_channel::Height == 1 && tile_channel::Ground == 2 && tile_channel::Walk == 4 &&
              tile_channel::Reach == 8 && tile_channel::Water == 16 && tile_channel::Materials == 32 &&
              tile_channel::Objects == 64 && tile_channel::Archetypes == 128);
static_assert(tile_setting::Blocked == 1 && tile_setting::Indoors == 2 && tile_setting::Bridge == 4 &&
              tile_setting::NoDraw == 8 && tile_setting::FeatherOverlay == 16);
static_assert(tile_cut::Full == 0 && tile_cut::DiagonalHalf == 1 && tile_cut::CornerQuarter == 2 &&
              tile_cut::CornerThreeQuarter == 3);

template <typename T> constexpr bool plain = std::is_standard_layout_v<T> && std::is_trivially_copyable_v<T>;
static_assert(plain<corner_result> && plain<cell_desc> && plain<ground_triangle> && plain<material_row> &&
              plain<walk_descriptor> && plain<surface_source> && plain<water_body> && plain<water_rectangle> &&
              plain<region_generations> && plain<corner_heights_cm> && plain<cell_cut> && plain<lattice_triangle> &&
              plain<object_placement> && plain<object_row> && plain<archetype_row>);

template <typename Product> size_t halo_offset(int32_t x, int32_t z) {
    return static_cast<size_t>(z + Product::halo) * Product::stride + static_cast<size_t>(x + Product::halo);
}

struct water_fixture {
    std::array<water_rectangle, 2> rectangles;
    std::array<water_body, 2> bodies;
    water_channel view;

    water_fixture(uint64_t generation, tile_origin origin, float seam_y)
        : rectangles{{{origin.x + 1, origin.z + 1, 1, 1}, {origin.x + 61, origin.z + 5, 3, 2}}},
          bodies{{{1.98F, 0, 1}, {seam_y, 1, 1}}}, view{generation, origin, bodies, rectangles} {}
};

std::shared_ptr<const water_channel> water_rows(uint64_t generation, tile_origin origin, float seam_y) {
    auto storage = std::make_shared<const water_fixture>(generation, origin, seam_y);
    return {storage, &storage->view};
}

void check_region_rows(tile_origin origin, float pool_width_metres) {
    const auto water = water_rows(9, origin, 4.98F);
    const auto& body = water->bodies[1];
    REQUIRE(body.rectangle_count == 1);
    REQUIRE(body.rectangle_offset == 1);
    const auto& pool = water->rectangles.subspan(body.rectangle_offset, body.rectangle_count).front();
    CHECK(pool.x == -3);
    CHECK(pool.z == 133);
    CHECK(pool.width == 3);
    CHECK(pool.height == 2);
    CHECK(pool.x + pool.width == 0);
    CHECK(pool.z + pool.height == 135);
    CHECK(static_cast<float>(pool.width) * water->origin.metres_per_tile == pool_width_metres);
    CHECK(halo_offset<height_channel>(-1, -1) == 0);
    CHECK(halo_offset<height_channel>(65, 65) == 4488);
    CHECK(halo_offset<ground_channel>(-2, -2) == 0);
    CHECK(halo_offset<ground_channel>(1, 2) == 275);
    CHECK(halo_offset<ground_channel>(65, 65) == 4623);
    const std::array<surface_source, 1> sources{{{{0, 2}, 1, 7, 3}}};
    const reach_channel reach{5, sources};
    CHECK(reach.sources[0].object_slot == 7);
    CHECK(reach.sources[0].surface_slot == 3);
}

bool valid_range(std::span<const uint8_t> bytes, text_range field) {
    if (!field.present)
        return field.offset_bytes == 0 && field.length_bytes == 0;
    return field.offset_bytes % 2 == 0 && field.length_bytes % 2 == 0 &&
           static_cast<uint64_t>(field.offset_bytes) + field.length_bytes <= bytes.size();
}

std::u16string read_text(std::span<const uint8_t> bytes, text_range field) {
    REQUIRE(field.present);
    REQUIRE(valid_range(bytes, field));
    const auto units = bytes.subspan(field.offset_bytes, field.length_bytes);
    std::u16string text(field.length_bytes / 2, u'\0');
    for (size_t i = 0; i < text.size(); ++i)
        text[i] = static_cast<char16_t>(unsigned{units[2 * i]} | (unsigned{units[2 * i + 1]} << 8U));
    return text;
}

const archetype_row* find_archetype_row(const archetypes_channel& channel, std::u16string_view key) {
    const auto key_of = [&](const archetype_row& row) { return read_text(channel.text_utf16le, row.key); };
    const auto found = std::ranges::lower_bound(channel.archetypes, key, {}, key_of);
    return found != channel.archetypes.end() && key_of(*found) == key ? &*found : nullptr;
}

void check_object_rows(tile_origin origin) {
    // A surrogate pair sorts before U+E000 by code units and after it by code points.
    constexpr std::array<uint8_t, 10> catalog_text{'k', 0, 0x3D, 0xD8, 0x00, 0xDE, 0x00, 0xE0, 'A', 0};
    constexpr text_range pair{2, 4, true}, letter{8, 2, true};
    constexpr std::array<text_range, 3> tags{letter, pair, letter};
    std::array<archetype_row, 3> kinds{};
    kinds[0].key = {0, 2, true};
    kinds[0].size_x = kinds[0].size_z = 1;
    kinds[1].key = pair;
    kinds[1].tag_offset = 1;
    kinds[1].tag_count = 2;
    kinds[2].key = {6, 2, true};
    kinds[2].tag_count = 1;
    const archetypes_channel archetypes{3, kinds, tags, catalog_text};
    const auto* tagged = find_archetype_row(archetypes, u"\U0001F600");
    REQUIRE(tagged != nullptr);
    REQUIRE(tagged->tag_count == 2);
    const auto own = archetypes.tags.subspan(tagged->tag_offset, tagged->tag_count);
    CHECK((read_text(archetypes.text_utf16le, own[0]) == u"\U0001F600"));
    CHECK((read_text(archetypes.text_utf16le, own[1]) == u"A"));
    CHECK(find_archetype_row(archetypes, u"\uE000") != nullptr);

    constexpr std::array<uint8_t, 4> object_text{'k', 0, 'x', 0};
    const object_placement placed{true, false, 1, 1, 9.0F, -5.0F, 3.0F, 0.0F};
    const std::array<object_row, 3> rows{{{2, 4294967301LL, {0, 2, true}, {origin.x + 4, origin.z + 2, 1}, 0, placed},
                                          {5, 4294967302LL, {2, 2, true}, {origin.x + 7, origin.z + 3, 1}, -1, {}},
                                          {9, 4294967303LL, {0, 2, true}, {origin.x + 4, origin.z + 2, 1}, 0, placed}}};
    const objects_channel objects{4, origin, rows, object_text};
    for (const auto& row : objects.objects) {
        const auto key = read_text(objects.text_utf16le, row.archetype_key);
        const auto* kind = find_archetype_row(archetypes, key);
        REQUIRE(row.placement.resolved == (kind != nullptr));
        if (!kind)
            continue;
        const auto centre =
            static_cast<float>(row.anchor_tile.x - objects.origin.x) + static_cast<float>(kind->size_x) / 2.0F;
        CHECK(row.placement.anchor_local_x == centre * objects.origin.metres_per_tile);
    }
    const auto found = std::ranges::lower_bound(objects.objects, 5U, {}, &object_row::object_slot);
    REQUIRE(found != objects.objects.end());
    REQUIRE(found->object_slot == 5);
    CHECK_FALSE(found->placement.resolved);
    CHECK(found->object_id == 4294967302LL);
    CHECK(found->anchor_tile.x - objects.origin.x == 7);
    CHECK(found->raw_rotation == -1);
}

void check_world_description() {
    constexpr std::array<region_coord, 3> resident{{{-1, 2}, {0, 2}, {-2, 3}}};
    constexpr std::array<region_coord, 1> unloaded{{{-1, 3}}};
    const world_description world{6, 4, 2.0F, resident, unloaded};
    const auto by_z_then_x = [](region_coord region) { return std::tuple(region.rz, region.rx); };
    const auto lists = [&](std::span<const region_coord> regions, region_coord region) {
        return std::ranges::binary_search(regions, by_z_then_x(region), {}, by_z_then_x);
    };
    CHECK(lists(world.resident, {-2, 3}));
    CHECK_FALSE(lists(world.known_unloaded, {-2, 3}));
    CHECK(lists(world.known_unloaded, {-1, 3}));
    CHECK_FALSE(lists(world.resident, {-1, 3}));
}

TEST_CASE("RegionRowsKeepTileUnitsAndSourceSlots" * doctest::test_suite("tiles_contract")) {
    const khaoz::fp::FpScope scope;
    check_region_rows({-64, 128, 2.0F}, 6.0F);
    constexpr std::array<uint8_t, 6> bytes{0x3D, 0xD8, 0x00, 0xDE, 'A', 0};
    material_row row{};
    row.name = {0, 4, true};
    row.texture = {4, 2, true};
    row.normal_texture = {6, 0, true};
    const materials_channel materials{7, std::span(&row, 1), bytes};
    const auto& material = materials.materials.front();
    const auto text = materials.text_utf16le;
    CHECK((read_text(text, material.name) == u"\U0001F600"));
    CHECK((read_text(text, material.texture) == u"A"));
    CHECK(read_text(text, material.normal_texture).empty());
    CHECK_FALSE(material.height_texture.present);
    CHECK(valid_range(text, material.height_texture));
    CHECK_FALSE(valid_range(text, {2, 0, false}));
    CHECK_FALSE(valid_range(text, {1, 2, true}));
    CHECK_FALSE(valid_range(text, {4, 1, true}));
    CHECK_FALSE(valid_range(text, {4, 4, true}));
    CHECK_FALSE(valid_range(text, {std::numeric_limits<uint32_t>::max() - 1, 4, true}));
    check_object_rows({-64, 128, 2.0F});
    check_world_description();
}

TEST_CASE("UnitScaleRegionControl" * doctest::test_suite("tiles_contract")) {
    const khaoz::fp::FpScope scope;
    check_region_rows({-64, 128, 1.0F}, 3.0F);
}

TEST_CASE("SignedSeamKeepsAxialTapsAndKnownUnloadedOwner" * doctest::test_suite("tiles_contract")) {
    const khaoz::fp::FpScope scope;
    auto rows = std::make_unique<std::array<corner_result, 4489>>();
    const corner_sample lifted{450, 4.5F, true, {-1, 2}, 0, 150, false};
    (*rows)[4420] = {lifted, lifted, corner_availability::Available, {{{0, 3}, {-1, 3}, {0, 2}, {-1, 2}}}, 4, {}};
    (*rows)[4419].legacy.height_cm = 100;
    (*rows)[4421].legacy.height_cm = 200;
    (*rows)[4353].legacy.height_cm = 300;
    (*rows)[4487].legacy.height_cm = 400;
    (*rows)[4488] = {{300, 3.0F, false, {}, 0, 0, false}, {}, corner_availability::Missing, {{{0, 3}}}, 1, {0, 3}};
    const height_channel heights{8, {-64, 128, 2.0F}, *rows};
    const auto corner = [&](int32_t x, int32_t z) -> const corner_result& {
        return heights.corners[halo_offset<height_channel>(x, z)];
    };
    const auto& seam = corner(64, 64);
    REQUIRE(seam.availability == corner_availability::Available);
    REQUIRE(seam.inspected_count == 4);
    CHECK((seam.inspected[0] == region_coord{0, 3}));
    CHECK((seam.inspected[1] == region_coord{-1, 3}));
    CHECK((seam.inspected[2] == region_coord{0, 2}));
    CHECK(seam.inspected[3] == seam.strict.owner);
    CHECK_FALSE(seam.strict.authored);
    CHECK(seam.strict.source_plane == 0);
    CHECK(seam.strict.source_cm == 150);
    CHECK(seam.strict.height_metres == 4.5F);
    CHECK(corner(63, 64).legacy.height_cm == 100);
    CHECK(corner(65, 64).legacy.height_cm == 200);
    CHECK(corner(64, 63).legacy.height_cm == 300);
    CHECK(corner(64, 65).legacy.height_cm == 400);
    CHECK(corner(65, 65).availability == corner_availability::Missing);
    CHECK((corner(65, 65).blocking_owner == region_coord{0, 3}));
    CHECK_FALSE(corner(65, 65).legacy.has_owner);
    auto unloaded = std::make_unique<std::array<corner_result, 4489>>();
    (*unloaded)[132] = {lifted, {}, corner_availability::KnownUnloaded, {{{0, 2}}}, 1, {0, 2}};
    const height_channel later{9, heights.origin, *unloaded};
    const auto& blocked = later.corners[halo_offset<height_channel>(64, 0)];
    CHECK(blocked.availability == corner_availability::KnownUnloaded);
    CHECK(blocked.inspected_count == 1);
    CHECK((blocked.blocking_owner == region_coord{0, 2}));
    CHECK_FALSE(blocked.strict.has_owner);
    CHECK(blocked.legacy.height_cm == 450);
}

float local_distance(int32_t tile, int32_t origin, float scale) {
    return static_cast<float>(static_cast<int64_t>(tile) - origin) * scale;
}

uint16_t paint_key(const cell_desc& cell, const ground_triangle& face) {
    return cell.overlay != 0 && face.overlay ? cell.overlay : cell.underlay;
}

struct planar {
    float x, z;
};

planar to_mesh(const walk_descriptor& row, planar region) {
    return {region.x * row.cos_yaw - region.z * row.sin_yaw, region.x * row.sin_yaw + region.z * row.cos_yaw};
}

planar to_region(const walk_descriptor& row, planar mesh) {
    return {mesh.x * row.cos_yaw + mesh.z * row.sin_yaw, -mesh.x * row.sin_yaw + mesh.z * row.cos_yaw};
}

auto source_order(const surface_source& source) {
    return std::tuple(source.region.rx, source.region.rz, source.plane, source.object_slot, source.surface_slot);
}

TEST_CASE("FarGroundKeepsAuthoredSplitAcrossCatalogReplacement" * doctest::test_suite("tiles_contract")) {
    const khaoz::fp::FpScope scope;
    constexpr tile_origin origin{1073741824, -1073741824, 2.0F};
    constexpr tile_coord tile{origin.x + 1, origin.z + 2, 1};
    constexpr ground_vertex sw{lattice_point::Sw, {2, 3, -4}}, se{lattice_point::Se, {4, 5, -4}};
    constexpr ground_vertex nw{lattice_point::Nw, {2, 6, -6}}, ne{lattice_point::Ne, {4, 3, -6}};
    constexpr ground_vertex outer_sw{lattice_point::Sw, {-4, 3, -4}}, outer_se{lattice_point::Se, {-2, 3, -4}};
    constexpr ground_vertex outer_nw{lattice_point::Nw, {-4, 3, -6}}, outer_ne{lattice_point::Ne, {-2, 3, -6}};
    constexpr ground_vertex halo_sw{lattice_point::Sw, {-2, 3, -4}}, halo_se{lattice_point::Se, {0, 3, -4}};
    constexpr ground_vertex halo_nw{lattice_point::Nw, {-2, 3, -6}}, halo_ne{lattice_point::Ne, {0, 3, -6}};
    constexpr ground_vertex cut_sw{lattice_point::Sw, {6, 3, -4}}, cut_se{lattice_point::Se, {8, 3, -4}};
    constexpr ground_vertex cut_nw{lattice_point::Nw, {6, 3, -6}}, cut_ne{lattice_point::Ne, {8, 3, -6}};
    constexpr tile_coord outer_tile{origin.x - 2, origin.z + 2, 1}, halo_tile{origin.x - 1, origin.z + 2, 1};
    constexpr tile_coord cut_tile{origin.x + 3, origin.z + 2, 1};
    const std::array<ground_triangle, 8> triangles{{{outer_sw, outer_se, outer_ne, true, outer_tile, 0},
                                                    {outer_sw, outer_ne, outer_nw, true, outer_tile, 1},
                                                    {halo_sw, halo_se, halo_ne, true, halo_tile, 0},
                                                    {halo_sw, halo_ne, halo_nw, true, halo_tile, 1},
                                                    {sw, se, nw, true, tile, 0},
                                                    {se, ne, nw, true, tile, 1},
                                                    {cut_sw, cut_se, cut_nw, false, cut_tile, 0},
                                                    {cut_se, cut_ne, cut_nw, true, cut_tile, 1}}};
    auto cells = std::make_unique<std::array<cell_desc, 4624>>();
    (*cells)[272] = {2, 0, 0, tile_cut::Full, 0, tile_cut::Full, true, true, 0, 2};
    (*cells)[273] = {2, 0, 0, tile_cut::Full, 0, tile_cut::Full, true, true, 2, 2};
    (*cells)[274] = {7, 2, tile_setting::NoDraw, tile_cut::CornerQuarter, 6, tile_cut::Full, false, false, 0, 0};
    (*cells)[275] = {7, 0, tile_setting::FeatherOverlay, tile_cut::DiagonalHalf, 5, tile_cut::Full, false, true, 4, 2};
    (*cells)[277] = {7, 2, 0, tile_cut::DiagonalHalf, 1, tile_cut::DiagonalHalf, false, true, 6, 2};
    const ground_channel ground{12, origin, *cells, triangles};
    uint32_t next_offset = 0;
    for (const auto& each : ground.cells) {
        if (each.triangle_count == 0)
            continue;
        CHECK(each.triangle_offset == next_offset);
        const auto own = ground.triangles.subspan(each.triangle_offset, each.triangle_count);
        for (uint32_t i = 0; i < each.triangle_count; ++i)
            CHECK(own[i].ordinal == i);
        next_offset += each.triangle_count;
    }
    CHECK(next_offset == ground.triangles.size());
    const auto& outer = ground.cells[halo_offset<ground_channel>(-2, 2)];
    REQUIRE(outer.triangle_count == 2);
    CHECK(ground.triangles[outer.triangle_offset].source.x == ground.origin.x - 2);
    const auto& hidden = ground.cells[halo_offset<ground_channel>(0, 2)];
    CHECK_FALSE(hidden.drawable);
    CHECK(hidden.triangle_count == 0);
    CHECK(hidden.underlay == 7);
    const auto& cell = ground.cells[halo_offset<ground_channel>(1, 2)];
    REQUIRE(cell.drawable);
    CHECK(cell.authored_shape == tile_cut::DiagonalHalf);
    CHECK(cell.raw_rotation == 5);
    CHECK_FALSE(cell.split_sw_ne);
    CHECK(cell.overlay == 0);
    CHECK(cell.effective_cut == tile_cut::Full);
    REQUIRE(cell.triangle_count == 2);
    const auto faces = ground.triangles.subspan(cell.triangle_offset, cell.triangle_count);
    CHECK(faces[0].a.label == lattice_point::Sw);
    CHECK(faces[0].b.label == lattice_point::Se);
    CHECK(faces[0].c.label == lattice_point::Nw);
    CHECK(faces[1].b.label == lattice_point::Ne);
    CHECK(faces[0].overlay);
    CHECK(faces[1].overlay);
    CHECK(paint_key(cell, faces[0]) == 7);
    CHECK(paint_key(cell, faces[1]) == 7);
    const auto& cut = ground.cells[halo_offset<ground_channel>(3, 2)];
    REQUIRE(cut.triangle_count == 2);
    const auto halves = ground.triangles.subspan(cut.triangle_offset, cut.triangle_count);
    CHECK(paint_key(cut, halves[0]) == 7);
    CHECK(paint_key(cut, halves[1]) == 2);
    CHECK(ground.cells[halo_offset<ground_channel>(2, 2)].triangle_count == 0);
    const auto& first = faces[0];
    CHECK(local_distance(first.source.x, ground.origin.x, ground.origin.metres_per_tile) == first.a.local_metres.x);
    CHECK(-local_distance(first.source.z, ground.origin.z, ground.origin.metres_per_tile) == first.a.local_metres.z);
    CHECK((first.a.local_metres.y + first.b.local_metres.y) * 0.5F == 4.0F);

    std::array<material_row, 2> before{};
    before[0].key = 2;
    before[0].id = 7;
    before[1].key = 7;
    before[1].id = 81;
    before[1].texture_repeats_per_metre = {0.5F, true};
    before[1].has_steep = true;
    before[1].steep_material_key = 2;
    auto after = before;
    after[1].id = 91;
    after[1].texture_repeats_per_metre.value = 2.0F;
    const materials_channel original{13, before, {}}, replacement{14, after, {}};
    const auto lookup = [](const materials_channel& channel, uint16_t key) -> const material_row& {
        const auto rows = channel.materials;
        const auto it = std::ranges::lower_bound(rows, key, {}, &material_row::key);
        REQUIRE(it != rows.end());
        REQUIRE(it->key == key);
        return *it;
    };
    const auto key = paint_key(cell, first);
    CHECK(lookup(replacement, key).id == 91);
    CHECK(lookup(original, key).id == 81);
    CHECK(lookup(replacement, key).texture_repeats_per_metre.value == 2.0F);
    CHECK(lookup(original, key).texture_repeats_per_metre.value == 0.5F);
    CHECK(lookup(original, lookup(original, key).steep_material_key).id == 7);
    CHECK(original.generation != replacement.generation);
}

struct authored_slot {
    bool present;
    float min_x, max_x, min_z, max_z;
};

bool zero_geometry(const walk_descriptor& row) {
    const std::array values{row.mesh_min_x,     row.mesh_max_x,     row.mesh_min_z,     row.mesh_max_z,
                            row.anchor_local_x, row.anchor_local_z, row.legacy_world_x, row.legacy_world_z,
                            row.anchor_y,       row.local_height,   row.top_y,          row.cos_yaw,
                            row.sin_yaw};
    return std::ranges::all_of(values, [](float value) { return value == 0.0F; }) && !row.roof;
}

TEST_CASE("OverhangingDeckResolvesBySourceTupleAcrossWindows" * doctest::test_suite("tiles_contract")) {
    const khaoz::fp::FpScope scope;
    constexpr tile_origin origin{1073741824, -1073741824, 2.0F};
    constexpr surface_source deck{{16777216, -16777216}, 1, 7, 3};
    constexpr std::array<uint8_t, 4> keys{'k', 0, 'p', 0};
    constexpr std::array<authored_slot, 4> slots{
        {{true, -1, 1, -2, 2}, {false, 0, 0, 0, 0}, {true, 2, 1, -2, 2}, {true, -1, 4, -2, 2}}};
    walk_descriptor unusable{};
    unusable.object_id = 4294967301LL;
    unusable.archetype_key = {0, 2, true};
    unusable.anchor_tile = {origin.x + 63, origin.z + 5, 1};
    unusable.rotated_size_x = 1;
    unusable.rotated_size_z = 2;
    std::array<walk_descriptor, 5> rows{unusable, unusable, unusable, unusable, unusable};
    for (uint32_t slot = 0; slot < slots.size(); ++slot)
        rows[slot].source = {deck.region, deck.plane, deck.object_slot, slot};
    rows[3] = {.source = deck,
               .object_id = unusable.object_id,
               .archetype_key = unusable.archetype_key,
               .anchor_tile = unusable.anchor_tile,
               .rotated_size_x = 1,
               .rotated_size_z = 2,
               .mesh_min_x = -1,
               .mesh_max_x = 4,
               .mesh_min_z = -2,
               .mesh_max_z = 2,
               .anchor_local_x = 127,
               .anchor_local_z = -12,
               .legacy_world_x = 2147483648.0F,
               .legacy_world_z = 2147483648.0F,
               .anchor_y = 3,
               .local_height = 1.5F,
               .top_y = 4.5F,
               .cos_yaw = 1,
               .sin_yaw = 0,
               .roof = true,
               .valid = true};
    rows[0] = rows[3];
    rows[0].source.surface_slot = 0;
    rows[0].mesh_max_x = 1;
    rows[0].local_height = 0.5F;
    rows[0].top_y = 3.5F;
    rows[4] = {.source = {deck.region, deck.plane, 8, 0},
               .object_id = 4294967302LL,
               .archetype_key = {2, 2, true},
               .anchor_tile = {origin.x + 10, origin.z + 20, 1},
               .rotated_size_x = 2,
               .rotated_size_z = 1,
               .mesh_min_x = -1,
               .mesh_max_x = 4,
               .mesh_min_z = -2,
               .mesh_max_z = 3,
               .anchor_local_x = 22,
               .anchor_local_z = -41,
               .legacy_world_x = 2147483648.0F,
               .legacy_world_z = 2147483648.0F,
               .anchor_y = 3,
               .local_height = 1,
               .top_y = 4,
               .cos_yaw = 0,
               .sin_yaw = -1,
               .roof = false,
               .valid = true};
    const walk_channel walk{10, origin, rows, keys};
    const std::array<surface_source, 3> local{rows[0].source, deck, rows[4].source};
    const std::array<surface_source, 1> overhang{deck};
    const reach_channel home{11, local}, east{12, overhang};
    CHECK(std::ranges::is_sorted(walk.surfaces, {}, [](const auto& row) { return source_order(row.source); }));
    CHECK(std::ranges::is_sorted(home.sources, {}, source_order));
    for (uint32_t slot = 0; slot < slots.size(); ++slot) {
        const auto& row = walk.surfaces[slot];
        const auto& rect = slots[slot];
        CHECK(row.valid == (rect.present && rect.min_x <= rect.max_x && rect.min_z <= rect.max_z));
        if (row.valid)
            continue;
        CHECK(zero_geometry(row));
        CHECK(std::ranges::count(home.sources, row.source) == 0);
    }
    REQUIRE(std::ranges::count(home.sources, east.sources.front()) == 1);
    CHECK(home.sources[1] == east.sources[0]);
    const auto found = std::ranges::find(walk.surfaces, east.sources.front(), &walk_descriptor::source);
    REQUIRE(found != walk.surfaces.end());
    REQUIRE(found->valid);
    CHECK(found->source.object_slot == 7);
    CHECK(found->source.surface_slot == 3);
    CHECK(found->object_id == 4294967301LL);
    CHECK((read_text(walk.text_utf16le, found->archetype_key) == u"k"));
    const float scale = walk.origin.metres_per_tile;
    const auto anchor = [&](const walk_descriptor& row) -> planar {
        return {local_distance(row.anchor_tile.x, walk.origin.x, scale) +
                    static_cast<float>(row.rotated_size_x) * 0.5F * scale,
                -local_distance(row.anchor_tile.z, walk.origin.z, scale) -
                    static_cast<float>(row.rotated_size_z) * 0.5F * scale};
    };
    CHECK(found->anchor_local_x == anchor(*found).x);
    CHECK(found->anchor_local_z == anchor(*found).z);
    CHECK(found->anchor_local_x + to_region(*found, {found->mesh_max_x, 0}).x > 64.0F * scale);
    CHECK(found->top_y == found->anchor_y + found->local_height);
    CHECK(found->roof);

    const auto& turned = walk.surfaces[4];
    CHECK(turned.anchor_local_x == anchor(turned).x);
    CHECK(turned.anchor_local_z == anchor(turned).z);
    const auto offset = to_region(turned, {turned.mesh_max_x, turned.mesh_max_z});
    CHECK(offset.x == -3.0F);
    CHECK(offset.z == 4.0F);
    const auto mesh = to_mesh(turned, {-3.0F, 4.0F});
    CHECK(mesh.x == 4.0F);
    CHECK(mesh.z == 3.0F);
}

TEST_CASE("WaterRimUnloadLeavesRetainedBodyIntact" * doctest::test_suite("tiles_contract")) {
    const khaoz::fp::FpScope scope;
    tile_region_products result{};
    result.water = water_rows(9, {-64, 128, 2.0F}, 4.98F);
    auto retained = result.water;
    result = {};
    result.water = water_rows(10, {-64, 128, 2.0F}, 2.98F);
    CHECK(retained->generation != result.water->generation);
    CHECK(retained->bodies[1].surface_y_metres == 4.98F);
    CHECK(result.water->bodies[1].surface_y_metres == 2.98F);
    CHECK(retained->bodies[0].surface_y_metres == result.water->bodies[0].surface_y_metres);
    CHECK(result.height == nullptr);
    CHECK(result.ground == nullptr);
    CHECK(result.walk == nullptr);
    CHECK(result.reach == nullptr);
    CHECK(result.materials == nullptr);
    CHECK(result.objects == nullptr);
    CHECK(result.archetypes == nullptr);
}

} // namespace
