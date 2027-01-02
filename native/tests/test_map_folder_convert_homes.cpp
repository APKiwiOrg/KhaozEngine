#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/open_map.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cmath>
#include <map>
#include <memory>
#include <ostream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

constexpr std::string_view metre_frame =
    R"({"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,"denominator":100},)"
    R"("rowDirection":"NegativeZ","datum":"WorldY0"})";
constexpr std::string_view outdoors = R"({"id":"exterior","anchor":{"surfaceId":"exterior","slotX":"0","slotZ":"0"}})";

std::string pose(std::string_view kind, std::string_view id, std::string_view numbers,
                 std::string_view pin = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa") {
    return R"({"kind":")" + std::string(kind) + R"(","ownerId":")" + std::string(id) + R"(","transform":{)" +
           std::string(numbers) + R"(},"sourceDigest":")" + std::string(pin) + "\"}";
}

std::string marker(std::string_view id, std::string_view position) {
    return R"({"payloadVersion":1,"id":")" + std::string(id) + R"(","name":")" + std::string(id) + R"(","position":{)" +
           std::string(position) + R"(},"yawRadians":0,"role":"landmark","enabled":true,"tags":[]})";
}

std::string light(std::string_view id, std::string_view owner, std::string_view position) {
    return R"({"payloadVersion":1,"id":")" + std::string(id) + R"(","owner":)" + std::string(owner) +
           R"(,"position":{)" + std::string(position) +
           R"(},"colour":{"x":1,"y":1,"z":1},"intensity":1,"radius":4,"castShadows":false})";
}

std::string water(std::string_view id, std::string_view rings = "") {
    return R"({"id":")" + std::string(id) + R"(","surfaceY":0.5,"medium":"a/water","renderMaterial":"pool-material",)" +
           R"("domain":{"frame":)" + std::string(metre_frame) +
           R"(,"rects":[{"minX":"5","minZ":"3","maxX":"6","maxZ":"4"}],"rings":[)" + std::string(rings) +
           R"(]},"covers":[]})";
}

/// Yard with things whose square is easy to get wrong.
std::string many_homes() {
    // The first pose takes its point to 63.99999999999999, and an addition in another order gives 64.
    constexpr std::string_view beside_border =
        R"("x":95.751485126555195,"y":0,"z":-20,"yawRadians":-2.859375,"scale":1.375)";
    constexpr std::string_view border_point = R"("x":19.875,"y":1,"z":14.375)";
    constexpr std::string_view turned = R"("x":10,"y":0,"z":-10,"yawRadians":1.5,"scale":2)";
    auto map = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
    map = changed(std::move(map), {R"("bounds":{"minX":-8,"minZ":-32,"maxX":72,"maxZ":0})",
                                   R"("bounds":{"minX":-512,"minZ":-512,"maxX":512,"maxZ":512})"});
    map = with_rows(std::move(map),
                    {"markers", marker("at-border", border_point) + "," + marker("turned", R"("x":30,"y":0,"z":40)")});
    map = with_rows(std::move(map),
                    {"lights", light("light-at-border", "null", border_point) + "," +
                                   light("light-of-post", R"({"scope":"World","kind":"Placement","id":"post"})",
                                         R"("x":300,"y":1,"z":300)")});
    constexpr std::string_view west_ring =
        R"({"vertices":[{"x":"-70","z":"-70","d":1},{"x":"-66","z":"-70","d":1},{"x":"-66","z":"-66","d":1}]})";
    map = with_rows(std::move(map), {"bodies", water("water-at-border") + "," + water("water-far") + "," +
                                                   water("water-west", west_ring)});
    map = with_rows(std::move(map),
                    {"attachments", R"({"placementId":"post","resourceId":"glow-light","resourceSha256":")" +
                                        std::string(64, 'b') + R"(","kind":"Light","children":[],"retired":true})"});
    constexpr std::string_view on_floor = R"({"owner":{"scope":"World","kind":"Surface","id":")";
    map = changed(std::move(map),
                  {R"("ownerSupports":[])",
                   R"("ownerSupports":[)" + std::string(on_floor) +
                       R"(cave-floor"},"support":{"kind":"Surface","surfaceId":"cave-floor"}},)" +
                       std::string(on_floor) + R"(exterior"},"support":{"kind":"Surface","surfaceId":"exterior"}}])"});
    map = changed(std::move(map), {R"("wadeSpeedScale":1}])",
                                   R"("wadeSpeedScale":1},{"key":"a/water","kind":"Water","wadeSpeedScale":1}])"});
    map = with_rows(
        std::move(map),
        {"nativeResourceTransforms",
         pose("Light", "light-at-border", beside_border) + "," + pose("Marker", "at-border", beside_border) + "," +
             pose("Marker", "turned", turned) + "," +
             pose("Record", "beside-outline",
                  R"("x":12.25,"y":0.5,"z":-3.125,"yawRadians":0.3709999918937683,"scale":1.2000000476837158)",
                  "19a450f9119bc800d5c3552b0e54186ea001857ddbb5be6ae0d7843dd70cb1d8") +
             "," + pose("Record", "far-outline", R"("x":0,"y":0,"z":0,"yawRadians":0,"scale":1)") + "," +
             pose("Surface", "loft", R"("x":130,"y":4,"z":70,"yawRadians":0,"scale":1)") + "," +
             pose("WaterBody", "water-at-border",
                  R"("x":56.771975740871625,"y":0,"z":-20,"yawRadians":0.25,"scale":1.875)") +
             "," + pose("WaterBody", "water-far", R"("x":200,"y":0,"z":100,"yawRadians":0,"scale":1)")});
    map = with_rows(std::move(map),
                    {"storeys", R"({"payloadVersion":1,"id":"of-tower","name":"Top","instanceId":"tower"})"});
    map =
        with_rows(std::move(map),
                  {"surfaces",
                   R"({"id":"loft","frame":)" + std::string(metre_frame) +
                       R"(,"role":"SupportFloor","presencePolicy":"Native","indoorSpan":{"id":"attic","parentSpace":)" +
                       std::string(outdoors) +
                       R"(,"lowerOffsetUnits":0,"upperOffsetUnits":300,"domainTags":[]},"semanticSha256":""})"});
    map = with_rows(
        std::move(map),
        {"surfacePatches",
         R"({"key":{"surfaceId":"loft","slotX":"0","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,)"
         R"("heights":"AAAAAAAAAAAAAAAAAAAAAA==","cells":"AAAAAAAAAAA=","presence":"AQAAAAAAAAA=",)"
         R"("cornerDependencies":[],"edgeSubdivisions":[],"records":[)"
         R"({"type":"space","id":"loft-room","kind":2,"parent":)" +
             std::string(outdoors) +
             R"(,"aliasOf":null,"domainTags":[],"walls":[],"portals":[],"links":[]},)"
             R"({"type":"space","id":"loft-alias","kind":2,"parent":)" +
             std::string(outdoors) +
             R"(,"aliasOf":{"id":"loft-room",)"
             R"("anchor":{"surfaceId":"loft","slotX":"0","slotZ":"0"}},"domainTags":[],"walls":[],"portals":[],"links":[]},)"
             R"({"type":"prism","id":"loft-room-domain","payloadVersion":1,"space":{"id":"loft-room",)"
             R"("anchor":{"surfaceId":"loft","slotX":"0","slotZ":"0"}},"parent":)" +
             std::string(outdoors) + R"(,"instanceId":"","storeyId":"bath/lower","footprint":{"frame":)" +
             std::string(metre_frame) +
             R"(,"rects":[{"minX":"-4","minZ":"0","maxX":"-3","maxZ":"1"}],"rings":[]},"lowerY":4,"upperY":7}]},)" +
             // An outline two squares away from the patch that it draws on.
             R"({"key":{"surfaceId":"cave-floor","slotX":"2","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,)"
             R"("heights":"AAAAAAAAAAAAAAAAAAAAAA==","cells":"AAAAAAAAAAA=","presence":"AQAAAAAAAAA=",)"
             R"("cornerDependencies":[],"edgeSubdivisions":[],"records":[{"type":"footprint","id":"far-outline",)"
             R"("space":)" +
             std::string(outdoors) +
             R"(,"lattice":{"surfaceId":"cave-floor","slotX":"0","slotZ":"0"},"slotCells":[0],)"
             R"("lower":{"kind":0,"surfaceId":"cave-floor","opening":null},)"
             R"("upper":{"kind":3,"surfaceId":null,"opening":null}}]})"});
    map = with_rows(
        std::move(map),
        {"regions",
         R"({"name":"polygon","shape":{"type":"polygon","points":[[100,150],[130,100],[70,70]]},"tags":[]},)"
         R"({"name":"disc","shape":{"type":"disc","centerX":65,"centerZ":65,"radius":4},"tags":[]},)"
         R"({"name":"corners","shape":{"type":"rect","minX":140,"minZ":150,"maxX":70,"maxZ":70},"tags":[]})"});
    // The object that the building left behind now stands in another square than the building.
    map = changed(std::move(map), {R"("id":"b/doorway","kind":"doorway","x":14.486716)",
                                   R"("id":"b/doorway","kind":"doorway","x":100.25)"});
    return with_floor_digests(changed(std::move(map), {R"("ownerId":"b/doorway","transform":{"x":14.486716729702172)",
                                                       R"("ownerId":"b/doorway","transform":{"x":100.25)"}));
}

/// A second layer of plants with one plant in each of two chunks of one region.
std::string with_second_layer(const std::string& map) {
    const auto layers = value_of(value_of(map, "foliage"), "layers");
    auto layer = std::string(layers.substr(1, layers.size() - 2));
    layer = changed(std::move(layer), {R"("id":"moss")", R"("id":"fern")"});
    layer = changed(std::move(layer), {R"("width":32,"depth":16)", R"("width":192,"depth":192)"});
    const auto one_plant = R"(,"density":"AQ)" + std::string(1364, 'A') + R"(=="})";
    const auto chunks = layer.find(R"("chunks":[)");
    REQUIRE(chunks != std::string::npos);
    layer.resize(chunks);
    layer.append(R"("chunks":[{"x":2,"z":1)" + one_plant + R"(,{"x":1,"z":2)" + one_plant + "]}");
    return changed(map, {layers, std::string(layers.substr(0, layers.size() - 1)) + "," + layer + "]"});
}

converted_folder converted(std::string_view text) {
    const auto opened = open_map::from_memory(text);
    if (const auto* refused = std::get_if<refusal>(&opened)) {
        CAPTURE(static_cast<int>(refused->reason));
        CAPTURE(refused->field_path().view());
        FAIL("the map does not open");
    }
    folder_budget budget;
    auto answer = convert_folder(*std::get<std::unique_ptr<open_map>>(opened), models_of("yard"), budget);
    if (const auto* failure = std::get_if<convert_failure>(&answer)) {
        CAPTURE(static_cast<int>(failure->fault));
        CAPTURE(failure->kind.view());
        CAPTURE(failure->name());
        CAPTURE(static_cast<int>(failure->reason.value_or(refusal_reason{})));
        FAIL("the map did not convert");
    }
    return std::get<converted_folder>(std::move(answer));
}

const written_file& file_of(const converted_folder& folder, const folder_file& name) {
    const auto found = std::ranges::find(folder.files, name, &written_file::name);
    REQUIRE(found != folder.files.end());
    return *found;
}

/// The square of every thing, by the name of its list and its own name.
std::map<std::string, square_place> homes_of(const converted_folder& folder) {
    std::map<std::string, square_place> homes;
    for (const auto& file : folder.files) {
        if (file.name.kind != folder_kind::things)
            continue;
        for (const auto line : split(file.text, '\n')) {
            if (!line.starts_with("{\""))
                continue;
            const auto list = line.substr(2, line.find('"', 2) - 2);
            const auto text = value_of(line, list);
            if (!text.starts_with('{'))
                continue;
            const canonical_object row(text);
            std::string name(list);
            if (const auto placement = row.find("placementId"))
                name.append(" ").append(canonical_decoded(*placement));
            else if (const auto owner = row.find("ownerId"))
                name.append(" ").append(canonical_inside(row.at("kind"))).append(" ").append(canonical_decoded(*owner));
            else if (const auto id = row.find("id"); id || row.find("name"))
                name.append(" ").append(canonical_decoded(id ? *id : row.at("name")));
            homes.emplace(std::move(name), file.name.place);
        }
    }
    return homes;
}

} // namespace

TEST_SUITE_BEGIN("map_folder_convert");

TEST_CASE("every thing stands in the square of its own place") {
    const auto folder = converted(many_homes());
    const auto homes = homes_of(folder);
    const std::vector<std::pair<std::string, square_place>> rows{
        {"marker at-border", {0, -1}},
        {"marker turned", {1, -2}},
        {"light light-at-border", {0, -1}},
        {"light light-of-post", {-1, -1}},
        {"water water-at-border", {0, -1}},
        {"water water-far", {3, 1}},
        {"water water-west", {-2, -1}},
        {"attachment post", {-1, -1}},
        {"surface loft", {2, 1}},
        {"storey of-tower", {0, -1}},
        {"storey village-storey", {0, 0}},
        {"storey bath/lower", {0, -1}},
        {"area polygon", {1, 1}},
        {"area disc", {0, 0}},
        {"area corners", {1, 1}},
        {"placement b/doorway", {1, -1}},
        {"transform Placement b/doorway", {1, -1}},
        {"transform Record beside-outline", {-1, -1}},
        {"transform Record far-outline", {0, -1}},
        {"light b/lamp", {1, -1}},
    };
    for (const auto& [name, square] : rows) {
        CAPTURE(name);
        const auto found = homes.find(name);
        REQUIRE(found != homes.end());
        CAPTURE(found->second.x);
        CAPTURE(found->second.z);
        CHECK(found->second == square);
    }
    // The page of places gives the point itself, which has to lie in the square beside it.
    const auto& places = file_of(folder, {folder_kind::places, {0, -1}}).text;
    const auto row = places.find(R"(["marker","at-border")");
    REQUIRE(row != std::string::npos);
    const auto cells = split(std::string_view(places).substr(row, places.find(']', row) - row), ',');
    REQUIRE(cells.size() == 11);
    CHECK(std::floor(std::stod(std::string(cells[6])) / 64) == std::stod(std::string(cells[9])));
}

TEST_CASE("a value that a file may hold in two forms gives the files of the one that C# saves") {
    struct spelling {
        std::string_view start;
        std::string_view zero;
        std::string_view tags;
    };
    const auto map = [](const spelling& form) {
        auto text = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
        text = changed(std::move(text), {"{", form.start});
        text = changed(std::move(text), {R"("surfaceY":0.5)", R"("surfaceY":)" + std::string(form.zero)});
        text = changed(std::move(text), {R"("wadeSpeedScale":1)", R"("wadeSpeedScale":)" + std::string(form.zero)});
        text = with_rows(std::move(text),
                         {"spawns", R"({"id":"owl","archetypeId":"owl","x":1,"z":2,"enabled":true,"tags":)" +
                                        std::string(form.tags) + "}"});
        text =
            with_rows(std::move(text), {"playerSpawns", R"({"id":"well","x":1,"z":2,"yaw":0,"enabled":true,"tags":)" +
                                                            std::string(form.tags) + "}"});
        return with_rows(std::move(text),
                         {"regions", R"({"name":"glade","shape":{"type":"disc","centerX":1,"centerZ":1,)"
                                     R"("radius":1},"tags":)" +
                                         std::string(form.tags) + "}"});
    };
    const auto saved = converted(map({"{", "0", "[]"}));
    const auto other = converted(map({R"({"terrainOverrides":{"cellSize":0.5,"tiles":[]},)", "-0.0", "null"}));
    REQUIRE(other.files.size() == saved.files.size());
    for (std::size_t at = 0; at < saved.files.size(); ++at) {
        CHECK(other.files[at].name == saved.files[at].name);
        CHECK(other.files[at].text == saved.files[at].text);
    }
}

TEST_CASE("media and the plants of two layers stand in the order of the format") {
    const auto folder = converted(with_second_layer(many_homes()));
    const auto& settings = file_of(folder, {folder_kind::settings}).text;
    const auto first = settings.find(R"("a/water")"), second = settings.find(R"("bath/water")");
    REQUIRE(second != std::string::npos);
    CHECK(first < second);
    CHECK(file_of(folder, {folder_kind::plants, {-1, -1}, 1}).text.find(R"("id":"moss")") != std::string::npos);
    const auto& fern = file_of(folder, {folder_kind::plants, {0, 0}, 2}).text;
    CHECK(fern.find(R"("id":"fern")") != std::string::npos);
    const auto east = fern.find(R"("x":2,"z":1,)"), south = fern.find(R"("x":1,"z":2,)");
    REQUIRE(south != std::string::npos);
    CHECK(east < south);
}

TEST_SUITE_END();
