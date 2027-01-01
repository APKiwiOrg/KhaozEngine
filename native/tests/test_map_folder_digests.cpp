#include "map_folder_copy.hpp"
#include "map_folder_fixture.hpp"
#include "map_loose_pieces.hpp"
#include "map_prefab_inventory_trace.hpp"

#include "worlddata/map/authored_identity.hpp"
#include "worlddata/map/folder_digests.hpp"
#include "worlddata/map/folder_hash.hpp"
#include "worlddata/map/model_digests.hpp"
#include "worlddata/map/open_map.hpp"
#include "worlddata/map/plant_dependencies.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/thing_digests.hpp"
#include "worlddata/map/verified_assets.hpp"
#include "worlddata/map/water_body.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <functional>
#include <map>
#include <ostream>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <vector>

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

namespace {

constexpr std::string_view example_placement =
    R"({"id":"door","kind":"door","x":2,"z":0.5,"y":0.25,"yaw":0,"scale":1,"tags":["door"],"numericId":"2","assetId":"tree","displayName":"Door"})";
constexpr std::string_view example_water =
    R"({"id":"pond","surfaceY":0,"medium":"fresh","renderMaterial":"blue","domain":{"frame":{"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"PositiveZ","datum":"WorldY0"},"rects":[{"minX":"0","minZ":"0","maxX":"1","maxZ":"1"}],"rings":[]},"covers":[]})";
constexpr std::string_view example_light =
    R"({"payloadVersion":1,"id":"lamp","owner":null,"position":{"x":1,"y":2,"z":3},"colour":{"x":1,"y":1,"z":1},"intensity":1,"radius":4,"castShadows":false})";
constexpr std::string_view example_spawn = R"({"id":"rat","archetypeId":"rat","x":1.5,"z":2,"enabled":true,"tags":[]})";
constexpr std::string_view example_patch =
    R"({"key":{"surfaceId":"f","slotX":"0","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,"heights":"AAAAAAAAAAAAAAAAZAAAAA==","cells":"AQACAAIBEQA=","presence":"AQAAAAAAAAA=","cornerDependencies":[],"edgeSubdivisions":[],"records":[{"type":"space","id":"yard","kind":1,"parent":null,"aliasOf":null,"domainTags":[],"walls":[],"portals":[],"links":[]},{"type":"strip","id":"w","lowerChain":{"id":"a","anchor":{"surfaceId":"f","slotX":"0","slotZ":"0"}},"upperChain":{"id":"b","anchor":{"surfaceId":"f","slotX":"0","slotZ":"0"}},"facing":0,"materialId":7}]})";
constexpr std::string_view example_settings =
    R"({"formatVersion":10,"id":"e","squareMetres":64,"regionSquares":8,"bounds":{"minX":-64,"minZ":-64,"maxX":64,"maxZ":64},"supportRecipe":"AuthoredBindingsV2","surfaces":[{"id":"f","frame":{"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"PositiveZ","datum":"WorldY0"},"role":"SupportFloor","presencePolicy":"Native"}],"water":{"media":[{"key":"fresh","kind":"Water","wadeSpeedScale":1}]},"nativeAssets":[],"numericIdHighWaterMark":"2"})";

std::vector<std::string_view>& list(square_rows& square, thing_list name) {
    return square.things[static_cast<std::size_t>(name)];
}

square_rows example_square() {
    square_rows square;
    list(square, thing_list::placement).push_back(example_placement);
    list(square, thing_list::water).push_back(example_water);
    list(square, thing_list::light).push_back(example_light);
    list(square, thing_list::spawn).push_back(example_spawn);
    square.patches.push_back(example_patch);
    square.chunks.push_back({1, -1, 0, sha256(std::vector<std::byte>(1024))});
    return square;
}

/// A name with its answer. Three kinds of things have a written answer under one name.
using named_answers = std::set<std::pair<std::string, std::string>>;

named_answers written_answers() {
    named_answers answers;
    const auto table = read_bytes("fixtures/map/format-10/examples.tsv");
    for (const auto line : split(table, '\n')) {
        const auto columns = split(line, '\t');
        REQUIRE(columns.size() == 3);
        answers.emplace(columns[0], columns[1]);
    }
    return answers;
}

constexpr std::string_view raised_pose = R"({"x":0,"y":1,"z":0,"yawRadians":0,"scale":1})";

struct chained_digests {
    std::string lower;
    std::string upper;
    std::string strip;
};

/// The strip of the example patch between a chain on the ground and one that its transform raises.
chained_digests example_chains(const khaoz::fp::FpScope& scope, std::string_view pose = raised_pose) {
    const auto chain = [](std::string_view id, std::string_view height) {
        std::string row(R"({"type":"chain","id":")");
        row.append(id).append(R"(","kind":1,"sourcePatch":null,"vertices":[{"vertex":{"surfaceId":"f","address":)");
        row.append(R"({"x":"0","z":"0","d":1}},"heightUnits":)").append(height);
        row.append(R"(},{"vertex":{"surfaceId":"f","address":{"x":"1","z":"0","d":1}},"heightUnits":)");
        return row.append(height).append("}]}");
    };
    const auto transform = std::string(R"({"kind":"Record","ownerId":"b","transform":)").append(pose).append("}");
    square_rows square;
    list(square, thing_list::transform).push_back(transform);
    const thing_digests things(scope, square);
    const auto still = [](std::string_view) { return std::optional<std::string_view>(); };
    const auto alone = [](std::string_view) { return std::string("a chain has no chain"); };
    chained_digests made;
    made.lower = things.record(chain("a", "0"), {still, alone});
    made.upper = things.record(chain("b", "300"), {still, alone});
    made.strip = things.record(canonical_items(value_of(example_patch, "records"))[1],
                               {still, [&](std::string_view reference) {
                                    return value_of(reference, "id") == R"("a")" ? made.lower : made.upper;
                                }});
    return made;
}

std::set<std::string> changed_kinds(const square_digests& before, const square_digests& after) {
    std::set<std::string> changed;
    for (std::size_t at = 0; at < before.size(); ++at)
        if (before[at] != after[at])
            changed.emplace(square_kind_names[at]);
    return changed;
}

} // namespace

TEST_CASE("every digest of a map folder gives its written answer" * doctest::test_suite("map_folder_digests")) {
    const khaoz::fp::FpScope scope;
    const auto square = example_square();
    std::map<std::string, std::string, std::less<>> made;
    const auto kinds = digest_square_kinds(scope, square, {});
    for (std::size_t at = 0; at < kinds.size(); ++at)
        made["kemap/" + std::string(square_kind_names[at]) + "/1"] = kinds[at].value_or("");

    const canonical_object settings(example_settings);
    const auto of_square = square_digest(scope, {0, 0}, kinds);
    const auto of_region = region_digest(scope, {0, 0}, std::array{placed_digest{{0, 0}, of_square}});
    const auto of_settings = settings_digest(scope, settings);
    const auto of_world = world_digest(scope, of_settings, std::array{placed_digest{{0, 0}, of_region}});
    made["kemap/square/1"] = of_square;
    made["kemap/region/1"] = of_region;
    made["kemap/settings/1"] = of_settings;
    made["kemap/world/1"] = of_world;
    made["kemap/walk-settings/1"] = walk_settings_digest(scope, settings);
    made["kemap/surface-settings/1"] =
        hex_text(surface_settings_digest(scope, canonical_items(settings.at("surfaces")).front()));
    made["kemap/foliage-authored/2"] =
        foliage_authored_digest(scope, of_settings, std::array{placed_digest{{0, 0}, made["kemap/plants/1"]}});

    const auto thing = thing_digests(scope, square).water(example_water);
    made["kemap/thing/1"] = thing;
    const auto quoted = "\"" + thing + "\"";
    made["kemap/reach/1"] =
        reach_digest(scope, std::array{reach_row{"\"water\"", "\"pond\"", "null", {0, 0}, quoted}}).value_or("");

    const auto authored = project_world_identity(of_world, std::string(64, '0'), {"b", 1, "o", 2});
    REQUIRE(std::holds_alternative<std::string>(authored));
    made["kemap/native-authored/3"] = std::get<std::string>(authored);

    asset_descriptor model;
    model.source_units_to_metres = 0.01F;
    model.render_bounds = {{-2, 0.5F, -3}, {2, 8, 3}};
    const auto collider = hex_text(sha256(std::as_bytes(std::span(std::string_view("collider")))));
    made["kemap/model-boxes/1"] = model_boxes_digest(scope, model, 0, {});
    made["kemap/model-solid/1"] = model_solid_digest(scope, model, collider, {});

    foliage::layer layer;
    layer.id = "bank";
    layer.number = 1;
    layer.origin_x = -6;
    layer.origin_z = -2;
    layer.cell_size = 0.25F;
    layer.width = 40;
    layer.depth = 16;
    layer.sampling = {"legacy-tile", 1, 0};
    made["kemap/foliage-batch/3"] = plant_off_raster_digest(scope, layer, {9, 0});
    made["kemap/water-medium/1"] = water_medium_manifest(scope, {"fresh", 1});

    const auto quarry = example_chains(scope);
    auto all = named_answers(made.begin(), made.end());
    for (const auto& digest : {quarry.lower, quarry.upper, quarry.strip})
        all.emplace("kemap/thing/1", digest);
    CHECK(all == written_answers());
}

TEST_CASE("a hash of a long text is the hash of its bytes" * doctest::test_suite("map_folder_digests")) {
    // The letters of one to four bytes, one with an escape, stand at every place where a piece of the text can end.
    const khaoz::fp::FpScope scope;
    std::string text;
    for (int n = 0; text.size() < 200'000; ++n)
        text.append(static_cast<std::size_t>(n % 7), 'a').append("\xC3\xA4\xE2\x82\xAC\xF0\x9F\x8C\x8A\"\n");
    const auto write = [&](form_writer& out) {
        out.text(text);
        out.encoded(std::string("\"").append(100'000, 'b').append("\""));
        out.text("end");
    };
    std::string whole;
    form_writer plain(scope, whole, member_order::written);
    plain.array([&] {
        plain.text("name");
        write(plain);
    });
    CHECK(hash_named_list(scope, "name", write) == khaoz::worlddata::sha256(std::as_bytes(std::span(whole))));
}

TEST_CASE("an edit changes only the digests that cover it" * doctest::test_suite("map_folder_digests")) {
    struct edit {
        std::string_view name;
        std::string_view from;
        std::string_view to;
        std::set<std::string> kinds;
    };
    const std::array edits{
        edit{"object number", R"("numericId":"2")", R"("numericId":"3")", {"game"}},
        edit{"object kind", R"("kind":"door")", R"("kind":"gate")", {"looks", "game"}},
        edit{"object name", R"("displayName":"Door")", R"("displayName":"Gate")", {}},
        edit{"object place", R"("x":2,)", R"("x":3,)", {"solid"}},
        edit{"object model", R"("assetId":"tree")", R"("assetId":"rock")", {"solid"}},
        edit{"water colour", R"("renderMaterial":"blue")", R"("renderMaterial":"red")", {"looks"}},
        edit{"water height", R"("surfaceY":0)", R"("surfaceY":1)", {"water"}},
        edit{"wall material", R"("materialId":7)", R"("materialId":8)", {"looks"}},
        edit{"wall side", R"("facing":0)", R"("facing":1)", {"rooms"}},
        edit{"light power", R"("intensity":1)", R"("intensity":2)", {"lights"}},
        edit{"ground height", "AAAAAAAAAAAAAAAAZAAAAA==", "AAAAAAAAAAAAAAAAyAAAAA==", {"ground"}},
        // The cell in base64: underlay 1 to 2, overlay 2 to 3, Blocked off, FeatherOverlay off, overlay 2 to 0, NoDraw
        // on.
        edit{"ground material", "AQACAAIBEQA=", "AgACAAIBEQA=", {"paint"}},
        edit{"overlay material", "AQACAAIBEQA=", "AQADAAIBEQA=", {"paint"}},
        edit{"walking flag", "AQACAAIBEQA=", "AQACAAIBEAA=", {"ground"}},
        edit{"feather", "AQACAAIBEQA=", "AQACAAIBAQA=", {"paint"}},
        edit{"cut without an overlay", "AQACAAIBEQA=", "AQAAAAIBEQA=", {"ground", "paint"}},
        edit{"hidden cell", "AQACAAIBEQA=", "AQACAAIBGQA=", {"ground"}},
    };
    const khaoz::fp::FpScope scope;
    const auto before = digest_square_kinds(scope, example_square(), {});
    for (const auto& change : edits) {
        CAPTURE(change.name);
        std::deque<std::string> texts;
        auto square = example_square();
        std::size_t places = 0;
        const auto apply = [&](std::string_view& row) {
            const auto at = row.find(change.from);
            if (at == std::string_view::npos)
                return;
            ++places;
            row = texts.emplace_back(row).replace(at, change.from.size(), change.to);
        };
        for (auto& rows : square.things)
            for (auto& row : rows)
                apply(row);
        for (auto& row : square.patches)
            apply(row);
        CHECK(places == 1);
        CHECK(changed_kinds(before, digest_square_kinds(scope, square, {})) == change.kinds);
    }
    SUBCASE("a floor that only paints is in no ground digest") {
        const paint_floors paint = paint_floors_of(
            std::array<std::string_view, 2>{R"({"id":"f","role":"PaintOverride"})", R"({"id":"g","role":"Ceiling"})"});
        CHECK(paint == paint_floors{R"("f")"});
        const auto digests = digest_square_kinds(scope, example_square(), paint);
        CHECK(changed_kinds(before, digests) == std::set<std::string>{"ground"});
        CHECK_FALSE(digests[static_cast<std::size_t>(square_kind::ground)]);
        // There a cell that is not drawn paints nothing.
        auto hidden = example_square();
        const auto patch = changed(std::string(example_patch), {"AQACAAIBEQA=", "AQACAAIBGQA="});
        hidden.patches.front() = patch;
        CHECK(changed_kinds(digests, digest_square_kinds(scope, hidden, paint)) == std::set<std::string>{"paint"});
    }
    SUBCASE("a transform counts for its square, whether anything has the name of its owner or not") {
        for (const auto& [kind, digest] : {std::pair<std::string_view, std::string_view>{"Placement", "solid"},
                                           {"Surface", "rooms"},
                                           {"Record", "rooms"},
                                           {"WaterBody", "water"},
                                           {"WaterMedium", "water"},
                                           {"Light", "lights"},
                                           {"Marker", "game"}}) {
            CAPTURE(kind);
            auto square = example_square();
            const auto resting = std::string(R"({"kind":")")
                                     .append(kind)
                                     .append(R"(","ownerId":"nobody","transform":{"x":1,"y":0,"z":2,)")
                                     .append(R"("yawRadians":0,"scale":1},"sourceDigest":""})");
            list(square, thing_list::transform).push_back(resting);
            CHECK(changed_kinds(before, digest_square_kinds(scope, square, {})) ==
                  std::set<std::string>{std::string(digest)});
        }
    }
    SUBCASE("a square without a row has no digest") {
        for (const auto& digest : digest_square_kinds(scope, {}, {}))
            CHECK_FALSE(digest);
    }
}

namespace {

/// Finds the things of a map by their kind and by their name, both as the exact bytes of a page.
class map_things {
  public:
    map_things(const map_files& files, std::string_view fixture) : fixture_(fixture) {
        for (const auto floor : files.surfaces)
            declarations_.emplace(value_of(floor, "id"), floor);
        constexpr std::array lists{std::pair{"placement", thing_list::placement},
                                   std::pair{"instance", thing_list::instance}, std::pair{"light", thing_list::light},
                                   std::pair{"water", thing_list::water}};
        for (const auto& [at, square] : files.squares) {
            for (const auto floor : square.of(thing_list::surface))
                declarations_.emplace(value_of(floor, "id"), floor);
            for (const auto row : square.of(thing_list::transform))
                if (value_of(row, "kind") == R"("Surface")")
                    floors_.emplace(value_of(row, "ownerId"), value_of(row, "transform"));
            for (const auto& [kind, list] : lists)
                for (const auto row : square.of(list))
                    things_.emplace(std::pair(kind, std::string(value_of(row, "id"))), thing{&square, row});
            for (const auto patch : square.patches) {
                const canonical_object key(value_of(patch, "key"));
                auto anchor = std::string("[").append(key.at("surfaceId")).append(",").append(key.at("slotX"));
                anchor.append(",").append(key.at("slotZ")).append("]");
                things_.emplace(std::pair("patch", std::move(anchor)), thing{&square, patch});
                for (const auto record : canonical_items(value_of(patch, "records"))) {
                    const auto id = value_of(record, "id");
                    things_.emplace(std::pair("record", std::string(id)), thing{&square, record});
                    records_.emplace(std::pair(value_of(patch, "key"), id), thing{&square, record});
                }
            }
        }
    }

    [[nodiscard]] std::string digest(const khaoz::fp::FpScope& scope, const std::string& kind,
                                     std::string_view name) const {
        const auto found = things_.find({kind, std::string(name)});
        REQUIRE(found != things_.end());
        const auto& [square, row] = found->second;
        const thing_digests things(scope, *square);
        if (kind == "placement")
            return things.placement(row);
        if (kind == "instance") {
            outside_things outside;
            if (fixture_ == "yard" && name == R"("a")")
                outside.paint.push_back(painted(R"("exterior")"));
            return things.instance(row, outside);
        }
        if (kind == "light")
            return things.light(row);
        if (kind == "water")
            return things.water(row);
        if (kind == "patch") {
            const auto floor = declarations_.find(value_of(value_of(row, "key"), "surfaceId"));
            if (floor != declarations_.end()) {
                const canonical_object authored(floor->second);
                if (const auto target = authored.find("paintTargetSurfaceId"); target && *target != "null")
                    return things.patch(row, painted(*target));
            }
            return things.patch(row);
        }
        return record_digest(scope, found->second);
    }

  private:
    struct thing {
        const square_rows* square;
        std::string_view row;
    };

    [[nodiscard]] paint_dependency painted(std::string_view name) const {
        REQUIRE_FALSE(floors_.contains(name));
        const auto cell = value_of(value_of(declarations_.at(name), "frame"), "cellUnitMetres");
        return {canonical_inside(name),
                {number(value_of(cell, "numerator")), number(value_of(cell, "denominator"))},
                std::nullopt};
    }

    [[nodiscard]] std::string record_digest(const khaoz::fp::FpScope& scope, const thing& record) const {
        const thing_sources sources{
            [this](std::string_view floor) {
                const auto moved = floors_.find(floor);
                return moved == floors_.end() ? std::nullopt : std::optional(moved->second);
            },
            [this, &scope](std::string_view reference) {
                return record_digest(scope, records_.at({value_of(reference, "anchor"), value_of(reference, "id")}));
            }};
        return thing_digests(scope, *record.square).record(record.row, sources);
    }

    std::string_view fixture_;
    std::map<std::string_view, std::string_view> declarations_;
    std::map<std::pair<std::string, std::string>, thing> things_;
    std::map<std::string_view, std::string_view> floors_;
    std::map<std::pair<std::string_view, std::string_view>, thing> records_;
};

/// Holds the rows of a region page against its pieces and gives the region digest that the start page must name.
std::string check_region(const khaoz::fp::FpScope& scope, map_files& files, const map_things& things, place region) {
    const auto stem = "r_" + std::to_string(region.first) + "_" + std::to_string(region.second);
    std::map<place, std::vector<reach_row>> reaching;
    const auto reach_page = files.folder / "pages" / (stem + ".reach.jsonl");
    if (std::filesystem::exists(reach_page))
        for (const auto line : files.rows(reach_page)) {
            const auto cells = canonical_items(line);
            if (cells.front() != R"("in")")
                continue;
            const place owner{number(cells[6]), number(cells[7])};
            const reach_row row{cells[3], cells[4], cells[5], {owner.first, owner.second}, cells[12]};
            CAPTURE(line);
            const auto kind = std::string(canonical_inside(row.kind));
            CHECK(things.digest(scope, kind, kind == "patch" ? row.anchor : row.id) == canonical_inside(row.digest));
            // A turned floor has a row in its own square too, and its ground has it in a digest already.
            if (const place at{number(cells[1]), number(cells[2])}; at != owner)
                reaching[at].push_back(row);
        }

    std::deque<std::string> digests;
    std::vector<placed_digest> squares;
    for (const auto line : files.rows(files.folder / "pages" / (stem + ".region.jsonl"))) {
        const canonical_object row(line);
        const auto found = row.find("square");
        if (!found)
            continue;
        const canonical_object square(*found);
        const place at{number(square.at("x")), number(square.at("z"))};
        CAPTURE(at.first);
        CAPTURE(at.second);
        auto paint = paint_floors_of(files.surfaces);
        const auto& rows = files.squares[at];
        paint.merge(paint_floors_of(rows.of(thing_list::surface)));
        const auto kinds = digest_square_kinds(scope, rows, paint);
        std::map<std::string_view, std::string_view> written;
        const canonical_object page(square.find("digests").value_or("{}"));
        for (const auto& member : page.members())
            written.emplace(member.name, canonical_inside(member.value));
        for (std::size_t kind = 0; kind < kinds.size(); ++kind) {
            CAPTURE(square_kind_names[kind]);
            const auto expected = written.find(square_kind_names[kind]);
            CHECK(kinds[kind].value_or("") == (expected == written.end() ? "" : expected->second));
        }
        const auto reach = square.find("reach");
        CHECK(reach_digest(scope, reaching[at]).value_or("") == (reach ? canonical_inside(*reach) : ""));
        if (!written.empty())
            squares.push_back(
                {{at.first, at.second}, digests.emplace_back(square_digest(scope, {at.first, at.second}, kinds))});
    }
    return region_digest(scope, {region.first, region.second}, squares);
}

} // namespace

TEST_CASE("the pages of the public maps hold the digests of their pieces" * doctest::test_suite("map_folder_digests")) {
    const khaoz::fp::FpScope scope;
    const auto table = read_bytes("fixtures/map/format-10/worlds.tsv");
    const auto maps = split(table, '\n');
    CHECK(maps.size() == public_maps().size());
    for (const auto line : maps) {
        const auto columns = split(line, '\t');
        CAPTURE(columns[0]);
        map_files files(columns[0]);
        const auto world = read_bytes(files.folder / "world.jsonl");
        CHECK(hex_text(sha256(std::as_bytes(std::span(std::string_view(world))))) == columns[1]);
        const canonical_object settings(files.settings_line);
        CHECK(settings_digest(scope, settings) == columns[2]);
        CHECK(walk_settings_digest(scope, settings) == columns[3]);

        const map_things things(files, columns[0]);
        std::vector<placed_digest> regions;
        for (const auto row : files.rows(files.folder / "world.jsonl")) {
            const auto found = canonical_object(row).find("region");
            if (!found)
                continue;
            const canonical_object region(*found);
            const place at{number(region.at("x")), number(region.at("z"))};
            const auto made = check_region(scope, files, things, at);
            if (const auto digest = region.find("digest")) {
                CHECK(made == canonical_inside(*digest));
                regions.push_back({{at.first, at.second}, canonical_inside(*digest)});
            }
        }
        CHECK(world_digest(scope, columns[2], regions) == columns[4]);
    }
}

TEST_CASE("the format text states the answers that the tests hold" * doctest::test_suite("map_folder_digests")) {
    const auto text = read_bytes("docs/MAP-FOLDER-FORMAT.md");
    for (const auto& [name, answer] : written_answers()) {
        CAPTURE(name);
        CHECK(text.find(std::string("`").append(answer).append("`")) != std::string::npos);
    }
    const auto heading = text.find("| Map | Revision | World digest |");
    REQUIRE(heading != std::string::npos);
    std::set<std::string, std::less<>> stated, written;
    for (const auto line : split(std::string_view(text).substr(heading), '\n'))
        if (line.find("` | `") != std::string_view::npos)
            stated.emplace(line.substr(0, line.rfind('|') + 1));
    const auto table = read_bytes("fixtures/map/format-10/worlds.tsv");
    for (const auto line : split(table, '\n')) {
        const auto columns = split(line, '\t');
        written.insert(std::string("| ")
                           .append(columns[0])
                           .append(" | `")
                           .append(columns[1])
                           .append("` | `")
                           .append(columns[4])
                           .append("` |"));
    }
    CHECK(stated == written);
}

TEST_CASE("the models page holds the digests of the models in use" * doctest::test_suite("map_folder_digests")) {
    const khaoz::fp::FpScope scope;
    std::size_t maps = 0;
    std::size_t prefabs = 0;
    for (const std::string_view name : {"cave", "river", "rooms", "shore", "stacked", "yard"}) {
        CAPTURE(name);
        const auto opened = open_map::from_folder(std::string("fixtures/map/maps/").append(name).append("/tiled"));
        REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
        const auto lease = std::get<std::unique_ptr<open_map>>(opened)->lease();
        const auto verified = verify_assets(map_prefab_inventory_trace::source(*lease.picture().root, name));
        REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
        folder_budget budget;
        model_digests models(scope, *std::get<std::shared_ptr<const verified_assets>>(verified), budget);
        map_files files(name);
        const auto page = files.folder / "pages/models.jsonl";
        if (!std::filesystem::exists(page))
            continue;
        ++maps;
        for (const auto line : files.rows(page)) {
            CAPTURE(line);
            const auto cells = canonical_items(line);
            const auto id = canonical_decoded(cells[1]);
            const bool prefab = cells[0] == R"("prefab")";
            prefabs += prefab;
            CHECK((prefab ? models.prefab_boxes(id) : models.asset_boxes(id)) == canonical_inside(cells[2]));
            CHECK((prefab ? models.prefab_solid(id) : models.asset_solid(id)) == canonical_inside(cells[3]));
        }
    }
    CHECK(maps == 4);
    CHECK(prefabs == 3);
}

TEST_CASE("each file of a model belongs to its digests" * doctest::test_suite("map_folder_digests")) {
    const khaoz::fp::FpScope scope;
    const auto models = models_of("yard");
    const auto* deck = models->graph().find_asset("deck");
    REQUIRE(deck != nullptr);
    const auto one = hash_of("one"), other = hash_of("other");
    using files = std::array<model_file, 2>;
    const files plain{{{"a", one}, {"b", one}}};
    const auto boxes = [&](const files& supports, const files& lights) {
        return model_boxes_digest(scope, *deck, 1, {supports, lights});
    };
    const auto solid = [&](const files& supports) { return model_solid_digest(scope, *deck, std::nullopt, supports); };
    for (const auto& changed : {files{{{"c", one}, {"b", one}}}, files{{{"a", other}, {"b", one}}},
                                files{{{"a", one}, {"c", one}}}, files{{{"a", one}, {"b", other}}}}) {
        CHECK(boxes(changed, plain) != boxes(plain, plain));
        CHECK(boxes(plain, changed) != boxes(plain, plain));
        CHECK(solid(changed) != solid(plain));
    }
}

TEST_CASE("the floors that a prefab file holds itself belong to its solid digest" *
          doctest::test_suite("map_folder_digests")) {
    const khaoz::fp::FpScope scope;
    constexpr std::string_view scene = "packed-local";
    const auto table = read_bytes("fixtures/map/prefab-inventory.tsv");
    const auto lines = split(table, '\n');
    const auto line = std::ranges::find_if(lines, [&](std::string_view text) { return split(text, '\t')[1] == scene; });
    REQUIRE(line != lines.end());
    const auto opened = open_map::from_memory(split(*line, '\t')[2]);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto lease = std::get<std::unique_ptr<open_map>>(opened)->lease();
    const auto verified = verify_assets(map_prefab_inventory_trace::source(*lease.picture().root, scene));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    folder_budget budget;
    model_digests models(scope, *std::get<std::shared_ptr<const verified_assets>>(verified), budget);
    // A second writer has made these.
    CHECK(models.prefab_solid("house") == "da2630f1115c4a628b4f0300e85bdb05");
    CHECK(models.prefab_boxes("house") == "19a7ead2346cdcaa988c4161a9f026b0");
}

TEST_CASE("every thing of the public maps gives its written digest" * doctest::test_suite("map_folder_digests")) {
    const khaoz::fp::FpScope scope;
    const auto table = read_bytes("fixtures/map/format-10/things.tsv");
    std::map<std::string, std::string, std::less<>> made, written;
    for (const std::string_view name : {"cave", "river", "rooms", "shore", "stacked", "yard"}) {
        const map_files files(name);
        const map_things things(files, name);
        for (const auto line : split(table, '\n')) {
            const auto columns = split(line, '\t');
            REQUIRE(columns.size() == 4);
            if (columns[0] != name)
                continue;
            const auto key = std::string(line.substr(0, line.size() - columns[3].size()));
            written.emplace(key, columns[3]);
            made.emplace(key, things.digest(scope, std::string(columns[1]), columns[2]));
        }
    }
    CHECK(made.size() == 159);
    CHECK(made == written);
}

TEST_CASE("a strip changes when only its chain moves" * doctest::test_suite("map_folder_digests")) {
    const khaoz::fp::FpScope scope;
    const auto before = example_chains(scope);
    const auto after = example_chains(scope, R"({"x":0,"y":2,"z":0,"yawRadians":0,"scale":1})");
    CHECK(after.lower == before.lower);
    CHECK(after.upper != before.upper);
    CHECK(after.strip != before.strip);
}
