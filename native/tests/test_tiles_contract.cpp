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
#include <type_traits>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

using read_signature = khaoz_status(tile_product_cache&, const version_lease&, region_read_request,
                                    tile_region_products&, region_read_refusal&) noexcept;
using retire_signature = void (tile_product_cache::*)(region_coord, int32_t, uint32_t);
using position_signature = vec3(const khaoz::fp::FpScope&, const version&, tile_coord, lattice_point, tile_origin);
static_assert(std::is_same_v<decltype(read_region_products), read_signature>);
static_assert(std::is_same_v<decltype(&tile_product_cache::retire), retire_signature>);
static_assert(std::is_same_v<decltype(lattice_position), position_signature>);
static_assert(tile_channel::Height == 1 && tile_channel::Ground == 2 && tile_channel::Walk == 4 &&
              tile_channel::Reach == 8 && tile_channel::Water == 16 && tile_channel::Materials == 32);

template <typename T> constexpr bool plain = std::is_standard_layout_v<T> && std::is_trivially_copyable_v<T>;
static_assert(plain<corner_result> && plain<cell_desc> && plain<ground_triangle> && plain<material_row> &&
              plain<walk_descriptor> && plain<surface_source> && plain<water_body> && plain<water_rectangle>);

template <typename Product> size_t halo_offset(int32_t x, int32_t z) {
    return static_cast<size_t>(z + 1) * Product::stride + static_cast<size_t>(x + 1);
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

void check_region_rows(tile_origin origin) {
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
    CHECK(static_cast<float>(pool.width) * water->origin.metres_per_tile == 3.0F * origin.metres_per_tile);
    CHECK(halo_offset<height_channel>(-1, -1) == 0);
    CHECK(halo_offset<height_channel>(65, 65) == 4488);
    CHECK(halo_offset<ground_channel>(-1, -1) == 0);
    CHECK(halo_offset<ground_channel>(64, 64) == 4355);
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

TEST_CASE("RegionRowsKeepTileUnitsAndSourceSlots" * doctest::test_suite("tiles_contract")) {
    const khaoz::fp::FpScope scope;
    check_region_rows({-64, 128, 2.0F});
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
}

TEST_CASE("UnitScaleRegionControl" * doctest::test_suite("tiles_contract")) {
    const khaoz::fp::FpScope scope;
    check_region_rows({-64, 128, 1.0F});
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

TEST_CASE("FarGroundKeepsAuthoredSplitAcrossCatalogReplacement" * doctest::test_suite("tiles_contract")) {
    const khaoz::fp::FpScope scope;
    constexpr tile_origin origin{1073741824, -1073741824, 2.0F};
    constexpr tile_coord tile{origin.x + 1, origin.z + 2, 1};
    constexpr ground_vertex sw{lattice_point::Sw, {2, 3, -4}}, se{lattice_point::Se, {4, 5, -4}};
    constexpr ground_vertex nw{lattice_point::Nw, {2, 6, -6}}, ne{lattice_point::Ne, {4, 3, -6}};
    const std::array<ground_triangle, 2> triangles{{{sw, se, nw, true, tile, 0}, {se, ne, nw, true, tile, 1}}};
    auto cells = std::make_unique<std::array<cell_desc, 4356>>();
    (*cells)[200] = {7, 0, 16, 1, 5, 0, false, true, 0, 2};
    const ground_channel ground{12, origin, *cells, triangles};
    const auto& cell = ground.cells[halo_offset<ground_channel>(1, 2)];
    REQUIRE(cell.drawable);
    CHECK(cell.authored_shape == 1);
    CHECK(cell.raw_rotation == 5);
    CHECK_FALSE(cell.split_sw_ne);
    CHECK(cell.overlay == 0);
    CHECK(cell.effective_cut == 0);
    REQUIRE(cell.triangle_count == 2);
    const auto faces = ground.triangles.subspan(cell.triangle_offset, cell.triangle_count);
    CHECK(faces[0].a.label == lattice_point::Sw);
    CHECK(faces[0].b.label == lattice_point::Se);
    CHECK(faces[0].c.label == lattice_point::Nw);
    CHECK(faces[1].ordinal == 1);
    CHECK(faces[1].b.label == lattice_point::Ne);
    CHECK(faces[1].overlay);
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
    before[1].tiles_per_metre = {0.5F, true};
    auto after = before;
    after[1].id = 91;
    after[1].tiles_per_metre.value = 2.0F;
    const materials_channel original{13, before, {}}, replacement{14, after, {}};
    const auto lookup = [&](const materials_channel& channel) -> const material_row& {
        const auto rows = channel.materials;
        const auto it = std::ranges::lower_bound(rows, cell.underlay, {}, &material_row::key);
        REQUIRE(it != rows.end());
        REQUIRE(it->key == cell.underlay);
        return *it;
    };
    CHECK(lookup(replacement).id == 91);
    CHECK(lookup(original).id == 81);
    CHECK(lookup(replacement).tiles_per_metre.value == 2.0F);
    CHECK(lookup(original).tiles_per_metre.value == 0.5F);
    CHECK(original.generation != replacement.generation);
}

TEST_CASE("OverhangingDeckResolvesBySourceTupleAcrossWindows" * doctest::test_suite("tiles_contract")) {
    const khaoz::fp::FpScope scope;
    constexpr tile_origin origin{1073741824, -1073741824, 2.0F};
    constexpr surface_source deck{{16777216, -16777216}, 1, 7, 3};
    constexpr std::array<uint8_t, 2> key{'k', 0};
    std::array<walk_descriptor, 2> rows{};
    rows[0].source = {deck.region, deck.plane, 7, 1};
    rows[0].object_id = 4294967301LL;
    rows[1] = {.source = deck,
               .object_id = rows[0].object_id,
               .archetype_key = {0, 2, true},
               .anchor_tile = {origin.x + 63, origin.z + 5, 1},
               .rotated_size_x = 1,
               .rotated_size_z = 2,
               .min_x = -1,
               .max_x = 4,
               .min_z = -2,
               .max_z = 2,
               .local_x = 127,
               .local_z = -12,
               .world_x = 2147483648.0F,
               .world_z = 2147483648.0F,
               .anchor_y = 3,
               .local_height = 1.5F,
               .top_y = 4.5F,
               .cos_yaw = 1,
               .sin_yaw = 0,
               .roof = true,
               .valid = true};
    const walk_channel walk{10, origin, rows, key};
    const std::array<surface_source, 2> local{{{deck.region, 1, 6, 3}, deck}};
    const std::array<surface_source, 1> overhang{deck};
    const reach_channel home{11, local}, east{12, overhang};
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
    const float x = local_distance(found->anchor_tile.x, walk.origin.x, scale) +
                    static_cast<float>(found->rotated_size_x) * 0.5F * scale;
    const float z = -local_distance(found->anchor_tile.z, walk.origin.z, scale) -
                    static_cast<float>(found->rotated_size_z) * 0.5F * scale;
    CHECK(found->local_x == x);
    CHECK(found->local_z == z);
    CHECK(found->local_x + found->max_x > 64.0F * scale);
    CHECK(found->top_y == found->anchor_y + found->local_height);
    CHECK(found->roof);
    CHECK_FALSE(walk.surfaces.front().valid);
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
}

} // namespace
