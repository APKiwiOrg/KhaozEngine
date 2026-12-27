#include "common/fp_scope.hpp"
#include "tiles_product_fixture.hpp"
#include "worlddata/tiles/byte_codec.hpp"
#include "worlddata/tiles/manifest_write.hpp"
#include "worlddata/tiles/marker_index.hpp"
#include "worlddata/tiles/prefab_write.hpp"
#include "worlddata/tiles/region_read.hpp"
#include "worlddata/tiles/region_write.hpp"

#include <array>
#include <cstddef>
#include <functional>
#include <limits>
#include <ostream>
#include <span>
#include <string_view>
#include <utility>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;

constexpr region_coord origin{0, 0};

std::string region_file(const test::product_publication& world, region_coord key) {
    refusal_detail error;
    return write_region_file(*world.snapshot, key, error);
}

std::string manifest_file(const test::product_publication& world, const save_rows& rows = {}) {
    refusal_detail error;
    return write_manifest_file(*world.snapshot, rows, error);
}

template <class Write> std::optional<refusal_detail> try_write(const Write& write) {
    refusal_detail error;
    try {
        static_cast<void>(write(error));
    } catch (const write_refused&) {
        return error;
    }
    return std::nullopt;
}

template <class Write> refusal_detail refusal_of(const Write& write) {
    refusal_detail error;
    REQUIRE_THROWS_AS(static_cast<void>(write(error)), write_refused);
    return error;
}

refusal_detail region_refusal(const test::product_publication& world, region_coord key) {
    return refusal_of([&](refusal_detail& error) { return write_region_file(*world.snapshot, key, error); });
}

refusal_detail manifest_refusal(const test::product_publication& world, const save_rows& rows = {}) {
    return refusal_of([&](refusal_detail& error) { return write_manifest_file(*world.snapshot, rows, error); });
}

region_object object_at(std::int64_t id, tile_coord tile, std::int32_t rotation = 0) {
    auto object = test::stored_object(std::string("crate"), tile, rotation);
    object.id = id;
    return object;
}

manifest_marker marker_at(nullable_manifest_text name, tile_coord tile) {
    return {std::move(name), tile.x, tile.z, tile.plane, std::nullopt};
}

/// As bytes FB EF BE and a zero, which are four plus signs in Base64 and one group more.
constexpr std::array<std::uint16_t, 2> plus_signs{0xeffb, 0x00be};

} // namespace

TEST_SUITE("tiles_write") {
    TEST_CASE("ARegionFileHasTheTrimAndTheOrderOfASave") {
        auto input = test::empty_world(4);
        auto& body = input.residents.emplace_back(test::empty_region(origin, 4));
        auto& ground = body.planes[0];
        ground.heights.emplace(2);
        ground.underlay.emplace(plus_signs);
        auto& above = body.planes[1];
        above.heights.emplace(2);
        above.overlay_rotation.emplace(1, std::uint8_t{1});
        above.settings.emplace(2);
        body.planes[2].settings.emplace(2);

        auto twin = object_at(4, {0, 0, 0}, -1);
        twin.archetype_id = std::string("later twin");
        twin.tags = manifest_text_rows{std::string("a"), std::nullopt};
        auto bare = object_at(5, {0, 0, 0});
        bare.archetype_id = std::nullopt;
        auto first = object_at(4, {0, 0, 0}, 7);
        first.tags = manifest_text_rows{};
        for (const auto& object :
             {object_at(1, {0, 0, 1}), object_at(2, {0, 1, 0}, 4), object_at(3, {1, 0, 0}), bare, first, twin})
            body.objects.emplace_back(object);

        auto tagged = marker_at(std::string("b"), {0, 0, 0});
        tagged.tags = manifest_text_rows{std::string("t")};
        auto above_all = marker_at(std::string("a"), {0, 0, 1});
        above_all.tags = manifest_text_rows{};
        // Half a pair, a whole pair and a unit above both: as UTF-8 the pair would come last.
        for (const auto& marker : {above_all, marker_at(std::u16string(1, u'\xe000'), {0, 0, 0}),
                                   marker_at(std::u16string{u'\xd83d', u'\xde00'}, {0, 0, 0}),
                                   marker_at(std::u16string{u'\xd800', u'\xe9', u'\xdc00', u'x'}, {0, 0, 0}), tagged,
                                   marker_at(std::nullopt, {0, 0, 0})})
            body.markers.emplace_back(marker);

        test::product_document document;
        const auto world = document.publish(input);

        const std::string expected =
            R"({"rx":0,"rz":0,"planes":[{"underlay":"\u002B\u002B\u002B\u002BAA=="},)"
            R"({"heights":"AAAAAA==","overlayRotation":"AQ=="},null,null],"objects":[)"
            R"({"id":4,"archetypeId":"crate","x":0,"z":0,"plane":0,"rotation":3},)"
            R"({"id":4,"archetypeId":"later twin","x":0,"z":0,"plane":0,"rotation":3,"tags":["a",null]},)"
            R"({"id":5,"x":0,"z":0,"plane":0,"rotation":0},)"
            R"({"id":3,"archetypeId":"crate","x":1,"z":0,"plane":0,"rotation":0},)"
            R"({"id":2,"archetypeId":"crate","x":0,"z":1,"plane":0,"rotation":0},)"
            R"({"id":1,"archetypeId":"crate","x":0,"z":0,"plane":1,"rotation":0}],"markers":[)"
            R"({"x":0,"z":0,"plane":0},{"name":"b","x":0,"z":0,"plane":0,"tags":["t"]},)"
            R"({"name":"\uFFFD\u00E9\uFFFDx","x":0,"z":0,"plane":0},{"name":"\uD83D\uDE00","x":0,"z":0,"plane":0},)"
            R"({"name":"\uE000","x":0,"z":0,"plane":0},{"name":"a","x":0,"z":0,"plane":1}]})";
        const auto written = region_file(world, origin);
        CHECK(written == expected);
    }

    TEST_CASE("AManifestFileHasTheMembersAndTheSpellingOfASave") {
        auto input = test::empty_world(2);
        auto& header = input.header;
        header.id = std::nullopt;
        header.display_name = std::string("Moor");
        header.tile_size = 1e-7F;
        header.plane_height = -0.0F;
        header.catalog_paths = manifest_text_rows{std::string("a.json"), std::nullopt};
        header.next_object_id = 9007199254740993;
        header.regions = {manifest_region{-3, 2, std::string{}}, manifest_region{5, -1, std::string{}}};
        header.foliage_action = header.clearance_action = block_action::replace;
        auto& meadow = header.foliage_layers.emplace().emplace_back().emplace();
        meadow.id = std::string("meadow");
        meadow.width = 3;
        meadow.height = 1;
        meadow.density = std::vector{std::byte{0xfb}, std::byte{0xef}, std::byte{0xbe}};
        meadow.archetypes = {foliage_archetype{std::string("fern"), 0.1F}};
        meadow.allowed_underlays = {3, 1};
        auto& bare = header.foliage_layers->emplace_back().emplace();
        bare.id = std::string("bare");
        bare.plane = 1;
        bare.exclude_indoors = false;
        auto& rules = header.clearance.emplace();
        rules.mesh_root = std::string("meshes");
        rules.rules = {clearance_rule{std::string("doors"), manifest_text_rows{},
                                      manifest_text_rows{std::string("wall"), std::nullopt}, 0.02F}};
        for (const region_coord key : {region_coord{0, 1}, region_coord{1, 0}})
            input.residents.push_back(test::empty_region(key, 2));
        input.residents.back().markers.emplace_back(marker_at(std::string("spawn"), {64, 0, 1}));

        save_rows rows;
        rows.hashes = {{5, -1, std::string("AbC")}, {-3, 2, std::nullopt}, {1, 0, std::string("as before")}};
        auto carried = marker_at(std::string("far"), {320, -64, 0});
        carried.tags = manifest_text_rows{};
        rows.markers.emplace_back(std::move(carried));
        test::product_document document;
        const auto world = document.publish(input);

        const auto own_file = region_file(world, {0, 1});
        const auto own_hash = digest_hex(sha256(std::as_bytes(std::span(own_file))));
        const std::string expected = R"({
  "$schema": "https://khaozengine.dev/schemas/tileworld.world.schema.json",
  "formatVersion": 1,
  "displayName": "Moor",
  "tileSize": 1E-07,
  "planeCount": 2,
  "planeHeight": -0,
  "catalogPaths": [
    "a.json",
    null
  ],
  "nextObjectId": 9007199254740993,
  "regions": [
    {
      "rx": 5,
      "rz": -1,
      "hash": "AbC"
    },
    {
      "rx": 1,
      "rz": 0,
      "hash": "as before"
    },
    {
      "rx": 0,
      "rz": 1,
      "hash": ")" + own_hash +
                                     R"("
    },
    {
      "rx": -3,
      "rz": 2
    }
  ],
  "foliageLayers": [
    {
      "id": "meadow",
      "plane": 0,
      "originX": 0,
      "originZ": 0,
      "cellSize": 0,
      "width": 3,
      "height": 1,
      "density": "++++",
      "seed": 0,
      "spacing": 0,
      "scaleMin": 0,
      "scaleMax": 0,
      "rootOffset": 0,
      "archetypes": [
        {
          "id": "fern",
          "weight": 0.1
        }
      ],
      "allowedUnderlays": [
        3,
        1
      ],
      "excludeIndoors": true,
      "excludeSolidObjects": true,
      "doorClearance": 0,
      "edgeFade": 0
    },
    {
      "id": "bare",
      "plane": 1,
      "originX": 0,
      "originZ": 0,
      "cellSize": 0,
      "width": 0,
      "height": 0,
      "density": "",
      "seed": 0,
      "spacing": 0,
      "scaleMin": 0,
      "scaleMax": 0,
      "rootOffset": 0,
      "archetypes": [],
      "excludeIndoors": false,
      "excludeSolidObjects": true,
      "doorClearance": 0,
      "edgeFade": 0
    }
  ],
  "clearance": {
    "meshRoot": "meshes",
    "cellSize": 0.1,
    "rules": [
      {
        "name": "doors",
        "subjectTags": [],
        "obstacleTags": [
          "wall",
          null
        ],
        "tolerance": 0.02
      }
    ]
  },
  "markers": [
    {
      "name": "far",
      "x": 320,
      "z": -64,
      "plane": 0,
      "tags": []
    },
    {
      "name": "spawn",
      "x": 64,
      "z": 0,
      "plane": 1
    }
  ]
})";
        const auto written = manifest_file(world, rows);
        CHECK(written == expected);
    }

    TEST_CASE("AManifestLeavesOutTheFoliageAndTheClearanceThatAWorldDoesNotHave") {
        auto input = test::empty_world();
        input.header.foliage_action = block_action::replace;
        input.header.foliage_layers.emplace();
        test::product_document document;

        const auto written = manifest_file(document.publish(input));
        CHECK(written.find("\"foliageLayers\"") == std::string::npos);
        CHECK(written.find("\"clearance\"") == std::string::npos);
        CHECK(written.ends_with("\"regions\": [],\n  \"markers\": []\n}"));
    }

    TEST_CASE("AMarkerIndexTakesTheLastOneOfEachName") {
        auto input = test::empty_world();
        input.header.regions = {manifest_region{5, 0, std::string{}}};
        const auto add = [&](region_coord key, std::vector<manifest_marker> markers) {
            auto& body = input.residents.emplace_back(test::empty_region(key));
            body.markers.assign(markers.begin(), markers.end());
        };
        // By Z and then X, whatever the order of the load was.
        add({0, 1}, {marker_at(std::string("gate"), {1, 64, 0})});
        add({1, 0}, {marker_at(std::string("gate"), {64, 0, 0}), marker_at(std::string("well"), {65, 0, 0}),
                     marker_at(std::string("well"), {66, 0, 0})});
        add({0, 0}, {marker_at(std::string("well"), {2, 0, 0}), marker_at(std::u16string(1, u'\xe000'), {3, 0, 0}),
                     marker_at(std::u16string{u'\xd83d', u'\xde00'}, {4, 0, 0})});
        const std::vector<std::optional<manifest_marker>> carried{
            marker_at(std::string("unloaded"), {320, 0, 0}), marker_at(std::string("gate"), {321, 0, 0}),
            marker_at(std::string("resident"), {5, 0, 0}), marker_at(std::string("unknown"), {-1, 0, 0}),
            marker_at(std::string("unloaded"), {322, 0, 0})};
        test::product_document document;
        const auto world = document.publish(input);

        refusal_detail error;
        std::vector<std::int32_t> places;
        for (const auto& marker : index_markers(*world.snapshot, carried, error))
            places.push_back(marker.x);
        CHECK(places == std::vector<std::int32_t>{1, 322, 66, 4, 3});
    }

    TEST_CASE("APrefabFileKeepsWhatItGetsInItsOrder") {
        const std::array<std::byte, 4> values{};
        prefab value;
        value.name = std::string("corner");
        value.width = 2;
        value.height = 1;
        value.plane_count = 3;
        auto& planes = value.planes.emplace(3);
        auto& ground = planes[0].emplace();
        ground.layers[0] = values;
        ground.layers[5] = std::span(values).first(2);
        planes[2].emplace();
        value.objects = {std::nullopt, prefab_object{std::nullopt, 9, -1, 4, 7, 2, 3, manifest_text_rows{}},
                         prefab_object{std::string("crate"), 0, 0, 0, 0, 1, 1, std::nullopt}};
        value.markers = {marker_at(std::string("b"), {1, 0, 0}), marker_at(std::string("a"), {0, 0, 0}), std::nullopt};

        const std::string expected = R"({
  "name": "corner",
  "width": 2,
  "height": 1,
  "planeCount": 3,
  "planes": [
    {
      "heightsRelative": "AAAAAA==",
      "settings": "AAA="
    },
    null,
    {}
  ],
  "objects": [
    null,
    {
      "x": 9,
      "z": -1,
      "plane": 4,
      "rotation": 7,
      "sizeX": 2,
      "sizeZ": 3,
      "tags": []
    },
    {
      "archetypeId": "crate",
      "x": 0,
      "z": 0,
      "plane": 0,
      "rotation": 0,
      "sizeX": 1,
      "sizeZ": 1
    }
  ],
  "markers": [
    {
      "name": "b",
      "x": 1,
      "z": 0,
      "plane": 0
    },
    {
      "name": "a",
      "x": 0,
      "z": 0,
      "plane": 0
    },
    null
  ]
})";
        refusal_detail error;
        CHECK(write_prefab_file(value, error) == expected);

        value.name = std::nullopt;
        value.planes.emplace();
        value.objects.reset();
        value.markers.reset();
        CHECK(write_prefab_file(value, error) ==
              "{\n  \"width\": 2,\n  \"height\": 1,\n  \"planeCount\": 3,\n  \"planes\": []\n}");

        value.planes.reset();
        const auto refused = refusal_of([&](refusal_detail& detail) { return write_prefab_file(value, detail); });
        CHECK(refused.write_reason == KHAOZ_TILES_WRITE_PREFAB_PLANES_MISSING);
    }

    TEST_CASE("ASaveRefusesThePlacementsThatALoadRefuses") {
        constexpr region_coord key{-1, 2};
        constexpr std::int32_t plane_count = 2;
        const khaoz::fp::FpScope scope;
        test::product_document document;
        std::size_t refusals = 0;
        for (const bool object : {true, false})
            for (const std::int32_t x : {-65, -64, -1, 0})
                for (const std::int32_t z : {127, 128, 191, 192})
                    for (const std::int32_t plane : {-1, 0, 1, 2}) {
                        CAPTURE(object);
                        CAPTURE(x);
                        CAPTURE(z);
                        CAPTURE(plane);
                        auto input = test::empty_world(plane_count);
                        auto& body = input.residents.emplace_back(test::empty_region(key, plane_count));
                        const auto place = "\"x\":" + std::to_string(x) + ",\"z\":" + std::to_string(z) +
                                           ",\"plane\":" + std::to_string(plane);
                        std::string text = R"({"rx":-1,"rz":2,"planes":[null,null],"objects":[)";
                        if (object) {
                            body.objects.emplace_back(object_at(7, {x, z, plane}));
                            text += R"({"id":7,"archetypeId":"crate",)" + place + R"(,"rotation":0}],"markers":[]})";
                        } else {
                            body.markers.emplace_back(marker_at(std::string("spawn"), {x, z, plane}));
                            text += R"(],"markers":[{"name":"spawn",)" + place + "}]}";
                        }
                        const auto world = document.publish(input);

                        region_block loaded;
                        refusal_detail from_load;
                        const auto status =
                            decode_region_body(scope, {text, "file", key}, plane_count, loaded, from_load);
                        const auto from_save = try_write(
                            [&](refusal_detail& error) { return write_region_file(*world.snapshot, key, error); });
                        REQUIRE((status != KHAOZ_OK) == from_save.has_value());
                        if (!from_save) {
                            CHECK(region_file(world, key) == text);
                            continue;
                        }
                        ++refusals;
                        CHECK(from_save->reason == from_load.reason);
                        CHECK(from_save->rx == from_load.rx);
                        CHECK(from_save->rz == from_load.rz);
                        CHECK(from_save->object_id == from_load.object_id);
                        CHECK(from_save->archetype_id == from_load.archetype_id);
                        CHECK(from_save->marker_name == from_load.marker_name);
                        CHECK(from_save->tile_x == from_load.tile_x);
                        CHECK(from_save->tile_z == from_load.tile_z);
                        CHECK(from_save->tile_plane == from_load.tile_plane);
                        CHECK(from_save->plane == from_load.plane);
                        CHECK(from_save->plane_count == from_load.plane_count);
                    }
        CHECK(refusals == 112);
    }

    TEST_CASE("ASaveRefusesARegionThatNoFileCanHold") {
        const auto refused = [](region_coord key, const std::function<void(test::region_draft&)>& damage) {
            auto input = test::empty_world(2);
            damage(input.residents.emplace_back(test::empty_region(key, 2)));
            test::product_document document;
            const auto world = document.publish(input);
            const auto direct = region_refusal(world, key);
            CHECK(direct.rx == key.rx);
            CHECK(direct.rz == key.rz);
            // A manifest needs the file for its hash.
            const auto indirect = manifest_refusal(world);
            CHECK(indirect.reason == direct.reason);
            CHECK(indirect.write_reason == direct.write_reason);
            CHECK(indirect.field == direct.field);
            return direct;
        };

        const auto planes = refused({3, 4}, [](test::region_draft& body) { body.planes.resize(3); });
        CHECK(planes.reason == KHAOZ_TILES_REASON_REGION_PLANE_COUNT_MISMATCH);
        CHECK(planes.actual_plane_count == 3);
        CHECK(planes.expected_plane_count == 2);

        const auto object =
            refused(origin, [](test::region_draft& body) { body.objects = {object_at(1, {0, 0, 0}), std::nullopt}; });
        CHECK(object.write_reason == KHAOZ_TILES_WRITE_SLOT_EMPTY);
        CHECK(object.field == "objects[1]");
        const auto marker = refused(origin, [](test::region_draft& body) { body.markers.emplace_back(); });
        CHECK(marker.write_reason == KHAOZ_TILES_WRITE_SLOT_EMPTY);
        CHECK(marker.field == "markers[0]");

        // Its far edge would be 2^31. Only an item asks for it.
        constexpr region_coord last{33554431, 0};
        const auto past = refused(
            last, [](test::region_draft& body) { body.objects.emplace_back(object_at(1, {2147483584, 0, 0})); });
        CHECK(past.write_reason == KHAOZ_TILES_WRITE_REGION_PAST_LAST_TILE);
        auto input = test::empty_world();
        input.residents.push_back(test::empty_region(last));
        test::product_document document;
        CHECK_FALSE(region_file(document.publish(input), last).empty());
    }

    TEST_CASE("AManifestChecksAResidentEvenWhenItsHashIsSupplied") {
        struct fault {
            std::string_view name;
            std::function<void(test::region_draft&)> damage;
        };
        const std::array faults{
            fault{"plane count", [](test::region_draft& body) { body.planes.resize(3); }},
            fault{"object bounds",
                  [](test::region_draft& body) { body.objects.emplace_back(object_at(1, {99, 0, 0})); }},
            fault{"marker bounds",
                  [](test::region_draft& body) {
                      body.markers.emplace_back(marker_at(std::string("spawn"), {99, 0, 0}));
                  }},
            fault{"marker plane",
                  [](test::region_draft& body) {
                      body.markers.emplace_back(marker_at(std::string("spawn"), {0, 0, 7}));
                  }},
            fault{"null object", [](test::region_draft& body) { body.objects.emplace_back(); }},
        };
        const save_rows rows{{{0, 0, std::string("from an earlier save")}}, {}};
        for (const auto& [name, damage] : faults) {
            CAPTURE(name);
            auto input = test::empty_world(2);
            damage(input.residents.emplace_back(test::empty_region(origin, 2)));
            test::product_document document;
            const auto world = document.publish(input);
            const auto direct = region_refusal(world, origin);
            const auto indirect =
                try_write([&](refusal_detail& error) { return write_manifest_file(*world.snapshot, rows, error); });
            CHECK(indirect.has_value());
            if (indirect) {
                CHECK(indirect->reason == direct.reason);
                CHECK(indirect->write_reason == direct.write_reason);
                CHECK(indirect->field == direct.field);
                CHECK(indirect->rx == direct.rx);
                CHECK(indirect->rz == direct.rz);
                CHECK(indirect->plane == direct.plane);
                CHECK(indirect->object_id == direct.object_id);
            }
        }
    }

    TEST_CASE("AManifestRefusesEveryNumberThatJsonCannotHold") {
        struct number {
            std::string_view field;
            std::function<float&(manifest&)> place;
        };
        const auto meadow = [](manifest& header) -> manifest_foliage& { return *header.foliage_layers->at(1); };
        const std::vector<number> numbers{
            {"tileSize", [](manifest& header) -> float& { return header.tile_size; }},
            {"planeHeight", [](manifest& header) -> float& { return header.plane_height; }},
            {"foliageLayers[1].originX", [&](manifest& header) -> float& { return meadow(header).origin_x; }},
            {"foliageLayers[1].originZ", [&](manifest& header) -> float& { return meadow(header).origin_z; }},
            {"foliageLayers[1].cellSize", [&](manifest& header) -> float& { return meadow(header).cell_size; }},
            {"foliageLayers[1].spacing", [&](manifest& header) -> float& { return meadow(header).spacing; }},
            {"foliageLayers[1].scaleMin", [&](manifest& header) -> float& { return meadow(header).scale_min; }},
            {"foliageLayers[1].scaleMax", [&](manifest& header) -> float& { return meadow(header).scale_max; }},
            {"foliageLayers[1].rootOffset", [&](manifest& header) -> float& { return meadow(header).root_offset; }},
            {"foliageLayers[1].doorClearance",
             [&](manifest& header) -> float& { return meadow(header).door_clearance; }},
            {"foliageLayers[1].edgeFade", [&](manifest& header) -> float& { return meadow(header).edge_fade; }},
            {"foliageLayers[1].archetypes[1].weight",
             [&](manifest& header) -> float& { return meadow(header).archetypes->at(1)->weight; }},
            {"clearance.cellSize", [](manifest& header) -> float& { return header.clearance->cell_size; }},
            {"clearance.rules[1].tolerance",
             [](manifest& header) -> float& { return header.clearance->rules->at(1)->tolerance; }}};

        auto input = test::empty_world();
        input.header.foliage_action = input.header.clearance_action = block_action::replace;
        for (const auto* id : {"grass", "meadow"}) {
            auto& layer = input.header.foliage_layers ? input.header.foliage_layers->emplace_back().emplace()
                                                      : input.header.foliage_layers.emplace().emplace_back().emplace();
            layer.id = std::string(id);
            layer.archetypes = {foliage_archetype{}, foliage_archetype{}};
        }
        input.header.clearance.emplace().rules = {clearance_rule{}, clearance_rule{}};
        test::product_document document;
        REQUIRE_FALSE(manifest_file(document.publish(input)).empty());
        for (const auto& [field, place] : numbers)
            for (const auto value : {std::numeric_limits<float>::quiet_NaN(), std::numeric_limits<float>::infinity(),
                                     -std::numeric_limits<float>::infinity()}) {
                CAPTURE(field);
                CAPTURE(value);
                auto broken = input;
                place(broken.header) = value;
                const auto refused = manifest_refusal(document.publish(broken));
                CHECK(refused.write_reason == KHAOZ_TILES_WRITE_NUMBER_NOT_FINITE);
                CHECK(refused.field == field);
            }
    }

    TEST_CASE("AManifestRefusesWhatALoadCouldNotFindAgain") {
        auto input = test::empty_world(2);
        input.header.regions = {manifest_region{-3, 2, std::string("listed")}};
        test::product_document document;

        const auto hash = manifest_refusal(document.publish(input));
        CHECK(hash.write_reason == KHAOZ_TILES_WRITE_REGION_HASH_MISSING);
        CHECK(hash.rx == -3);
        CHECK(hash.rz == 2);

        save_rows rows;
        rows.hashes = {{-3, 2, std::string("known")}};
        rows.markers = {marker_at(std::nullopt, {-192, 128, 0})};
        const auto carried = manifest_refusal(document.publish(input), rows);
        CHECK(carried.write_reason == KHAOZ_TILES_WRITE_SLOT_EMPTY);
        CHECK(carried.field == "markers[0].name");
        CHECK(carried.rx == -3);

        rows.markers.clear();
        auto nameless = input;
        nameless.residents.push_back(test::empty_region({1, 0}, 2));
        nameless.residents.back().markers.emplace_back(marker_at(std::nullopt, {64, 0, 0}));
        const auto resident = manifest_refusal(document.publish(nameless), rows);
        CHECK(resident.write_reason == KHAOZ_TILES_WRITE_MARKER_NAME_MISSING);
        CHECK(resident.rx == 1);

        const auto foliage = [&](manifest_text id, std::int32_t plane) {
            auto broken = input;
            broken.header.foliage_action = block_action::replace;
            auto& layers = broken.header.foliage_layers.emplace();
            layers.emplace_back().emplace().id = std::string("grass");
            auto& layer = layers.emplace_back().emplace();
            layer.id = std::move(id);
            layer.plane = plane;
            return broken;
        };
        const auto refused = [&](const test::product_input& broken) {
            return manifest_refusal(document.publish(broken), rows);
        };
        CHECK_FALSE(manifest_file(document.publish(foliage(std::string("Grass"), 1)), rows).empty());
        const auto twice = refused(foliage(std::string("grass"), 1));
        CHECK(twice.reason == KHAOZ_TILES_REASON_FOLIAGE_LAYER_DUPLICATE);
        CHECK(twice.layer_id == "grass");
        const auto two_spellings = foliage(std::u16string(u"grass"), 1);
        const auto duplicate = try_write([&](refusal_detail& error) {
            return write_manifest_file(*document.publish(two_spellings).snapshot, rows, error);
        });
        CHECK(duplicate.has_value());
        if (duplicate)
            CHECK(duplicate->reason == KHAOZ_TILES_REASON_FOLIAGE_LAYER_DUPLICATE);
        for (const std::int32_t plane : {-1, 2}) {
            const auto outside = refused(foliage(std::string("moss"), plane));
            CHECK(outside.reason == KHAOZ_TILES_REASON_FOLIAGE_PLANE_OUTSIDE_WORLD);
            CHECK(outside.layer_id == "moss");
            CHECK(outside.plane == plane);
            CHECK(outside.plane_count == 2);
        }
    }

    TEST_CASE("AWorldWithNegativePlaneCountStillUsesUnsignedFoliageBounds") {
        auto input = test::empty_world();
        input.header.plane_count = -1;
        input.header.foliage_action = block_action::replace;
        auto& layer = input.header.foliage_layers.emplace().emplace_back().emplace();
        layer.id = std::string("grass");
        layer.plane = 0;
        test::product_document document;
        const auto world = document.publish(input);
        std::string text;
        const auto refusal = try_write([&](refusal_detail& error) {
            text = write_manifest_file(*world.snapshot, {}, error);
            return text;
        });
        CHECK_FALSE(refusal.has_value());
        CHECK(text.find("\"planeCount\": -1") != std::string::npos);
        CHECK(text.find("\"id\": \"grass\"") != std::string::npos);
    }

    TEST_CASE("AFileNeedsTheWholeOfWhatItHolds") {
        auto input = test::empty_world();
        input.header.regions = {manifest_region{5, 0, std::string{}}};
        input.residents.push_back(test::empty_region(origin));
        test::product_document document;
        const auto whole = document.publish(input);
        for (const region_coord key : {region_coord{5, 0}, region_coord{9, 9}}) {
            const auto refused = region_refusal(whole, key);
            CHECK(refused.admission_reason == KHAOZ_TILES_INCOMPLETE_SCOPE);
        }

        input.header_covered = false;
        test::product_document headless;
        const auto body_only = headless.publish(input);
        for (const auto& refused : {region_refusal(body_only, origin), manifest_refusal(body_only)})
            CHECK(refused.admission_reason == KHAOZ_TILES_INCOMPLETE_SCOPE);

        input.header_covered = true;
        input.all_residents = false;
        test::product_document partial;
        const auto some = partial.publish(input);
        CHECK_FALSE(region_file(some, origin).empty());
        const auto refused = manifest_refusal(some);
        CHECK(refused.admission_reason == KHAOZ_TILES_INCOMPLETE_SCOPE);

        input.residents.front().planes.front().coverage = 1;
        const auto uncovered = region_refusal(partial.publish(input), origin);
        CHECK(uncovered.admission_reason == KHAOZ_TILES_UNCOVERED_FIELD);
        CHECK(uncovered.rx == 0);
    }
}
