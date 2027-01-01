#include "map_random_ground.hpp"

#include "map_prefab_inventory_trace.hpp"
#include "map_random_assets.hpp"
#include "map_random_pages.hpp"
#include "map_random_window.hpp"
#include "map_random_world.hpp"

#include "worlddata/common/base64.hpp"
#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/folder_row_form.hpp"
#include "worlddata/map/ground_surface.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/surface_patch.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <ostream>
#include <stdexcept>
#include <string>
#include <utility>
#include <variant>
#include <vector>

namespace map_random {
namespace {

using namespace khaoz::worlddata::map;

constexpr int slot_cells = 64;
constexpr int cell_metres = 4;

constexpr std::string_view outdoor_floor = "exterior";
constexpr std::string_view second_floor = "field";

struct patch_extent {
    int slot_x;
    int slot_z;
    int x;
    int z;
    int width;
    int depth;
    std::string_view floor = outdoor_floor;
};

row patch_key(const patch_extent& area) {
    auto key = row::read(R"({"surfaceId":"","slotX":"0","slotZ":"0"})");
    key.set("surfaceId", row::text(area.floor));
    key.set("slotX", row::text(std::to_string(area.slot_x)));
    key.set("slotZ", row::text(std::to_string(area.slot_z)));
    return key;
}

row footprint(const patch_extent& area) {
    auto record = row::read(R"({"type":"footprint","id":"exterior-domain","space":{"id":"exterior",
        "anchor":{"surfaceId":"exterior","slotX":"0","slotZ":"0"}},"lattice":{},"slotCells":[],
        "lower":{"kind":0,"surfaceId":"exterior","opening":null},"upper":{"kind":3,"surfaceId":null,"opening":null}})");
    if (area.floor != outdoor_floor || area.slot_x != 0 || area.slot_z != 0)
        record.set("id", row::text(std::string(area.floor) + "-domain/" + std::to_string(area.slot_x) + "/" +
                                   std::to_string(area.slot_z)));
    record.set("lattice", patch_key(area));
    record.get("lower").set("surfaceId", row::text(area.floor));
    auto& cells = record.get("slotCells").elements();
    cells.reserve(static_cast<std::size_t>(area.width) * static_cast<std::size_t>(area.depth));
    for (int z = area.z; z < area.z + area.depth; ++z)
        for (int x = area.x; x < area.x + area.width; ++x)
            cells.push_back(row::integer(z * slot_cells + x));
    return record;
}

std::vector<std::byte> heights(const patch_extent& area) {
    std::vector<std::byte> bytes;
    bytes.reserve(4 * (static_cast<std::size_t>(area.width) + 1) * (static_cast<std::size_t>(area.depth) + 1));
    const auto lower = 10 * area.slot_x + 5 * area.slot_z;
    for (int z = 0; z <= area.depth; ++z) {
        for (int x = 0; x <= area.width; ++x) {
            const auto edge = x == 0 || z == 0 || x == area.width || z == area.depth;
            const auto height = static_cast<std::uint32_t>(edge ? 0 : lower);
            for (unsigned byte = 0; byte < 4; ++byte)
                bytes.push_back(static_cast<std::byte>((height >> (8 * byte)) & 0xffU));
        }
    }
    return bytes;
}

row patch(const patch_extent& area, const row& outdoors) {
    auto result = row::read(R"({"key":{},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,
                                "heights":"","cells":"","presence":"","cornerDependencies":[],
                                "edgeSubdivisions":[],"records":[]})");
    result.set("key", patch_key(area));
    result.set("cellMinX", row::integer(area.x));
    result.set("cellMinZ", row::integer(area.z));
    result.set("width", row::integer(area.width));
    result.set("depth", row::integer(area.depth));
    const auto count = static_cast<std::size_t>(area.width) * static_cast<std::size_t>(area.depth);
    std::vector<std::byte> cells(count * 8), presence(((count + 63) / 64) * 8);
    for (std::size_t index = 0; index < count; ++index) {
        cells[index * 8] = std::byte{1};
        presence[index / 8] |= static_cast<std::byte>(1U << (index % 8));
    }
    result.set("heights", row::text(khaoz::worlddata::encode_base64(heights(area))));
    result.set("cells", row::text(khaoz::worlddata::encode_base64(cells)));
    result.set("presence", row::text(khaoz::worlddata::encode_base64(presence)));
    auto& records = result.get("records").elements();
    if (area.floor == outdoor_floor && area.slot_x == 0 && area.slot_z == 0)
        records.push_back(outdoors);
    records.push_back(footprint(area));
    return result;
}

patch_digest digest_of(const row& patch, int x, int z) {
    const auto parsed = row_form::read_patch(patch.json());
    return {{"exterior", x, z}, std::get<khaoz::worlddata::digest256>(surface_patch_digest(parsed))};
}

void digest_surface(row& surface, std::vector<patch_digest> digests) {
    const auto text = "[" + surface.json() + "]";
    const auto surfaces_read = read_surfaces(json_value::document(text));
    if (surfaces_read.empty())
        throw std::logic_error("The generated ground surface is missing");
    const auto& parsed = surfaces_read.front().surface;
    if (!parsed)
        throw std::logic_error("Could not read the generated ground surface");
    const khaoz::fp::FpScope scope;
    if (const auto digest = surface_digest(*parsed, patch_list_text(std::move(digests), scope), scope))
        surface.set("semanticSha256", row::text(*digest));
    else
        throw std::logic_error("Could not digest the generated ground surface");
}

void refresh_surface(const row& document, row& surface) {
    const auto id = surface.get("id").text();
    std::vector<patch_digest> digests;
    for (const auto& patch : document.get("surfacePatches").elements()) {
        if (patch.get("key").get("surfaceId").text() != id)
            continue;
        const auto parsed = row_form::read_patch(patch.json());
        const auto key = parsed.data().key;
        digests.push_back(
            {{id, key.slot_x, key.slot_z}, std::get<khaoz::worlddata::digest256>(surface_patch_digest(parsed))});
    }
    digest_surface(surface, std::move(digests));
}

row& surface_named(row& document, std::string_view id) {
    auto& surfaces = document.get("surfaces").elements();
    const auto found =
        std::ranges::find_if(surfaces, [&](const auto& surface) { return surface.get("id").text() == id; });
    if (found == surfaces.end())
        throw std::logic_error("The yard fixture needs the floor " + std::string(id));
    return *found;
}

} // namespace

void cover_exterior(row& document, ground_rectangle bounds) {
    constexpr int border = 8;
    auto& surfaces = document.get("surfaces").elements();
    const auto exterior =
        std::ranges::find_if(surfaces, [](const auto& surface) { return surface.get("id").text() == "exterior"; });
    auto& patches = document.get("surfacePatches").elements();
    const auto original = std::ranges::find_if(
        patches, [](const auto& value) { return value.get("key").get("surfaceId").text() == "exterior"; });
    if (original == patches.end() || exterior == surfaces.end())
        throw std::logic_error("The yard fixture needs its exterior");
    const auto outdoors = original->get("records").elements().front();
    patches.erase(original);

    const auto first_x = (bounds.min_x - border) / cell_metres;
    const auto last_x = (bounds.max_x + border) / cell_metres;
    const auto first_z = (-bounds.max_z - border) / cell_metres;
    const auto last_z = (-bounds.min_z + border) / cell_metres;
    std::vector<patch_digest> digests;
    for (int z = -1; z <= 0; ++z) {
        for (int x = -1; x <= 0; ++x) {
            const auto local_x = std::max(first_x - x * slot_cells, 0);
            const auto local_z = std::max(first_z - z * slot_cells, 0);
            const auto width = std::min(last_x - x * slot_cells, slot_cells) - local_x;
            const auto depth = std::min(last_z - z * slot_cells, slot_cells) - local_z;
            auto made = patch({x, z, local_x, local_z, width, depth}, outdoors);
            const auto parsed = row_form::read_patch(made.json());
            digests.push_back(
                {{"exterior", x, z}, std::get<khaoz::worlddata::digest256>(surface_patch_digest(parsed))});
            patches.push_back(std::move(made));
        }
    }
    digest_surface(*exterior, std::move(digests));
}

void cover_every_square(row& document, ground_rectangle bounds) {
    constexpr int strip = 4;
    auto& exterior = surface_named(document, outdoor_floor);
    auto& patches = document.get("surfacePatches").elements();
    const auto original = std::ranges::find_if(
        patches, [](const auto& value) { return value.get("key").get("surfaceId").text() == outdoor_floor; });
    if (original == patches.end())
        throw std::logic_error("The yard fixture needs its exterior");
    const auto outdoors = original->get("records").elements().front();
    patches.erase(original);
    for (int z = -bounds.max_z / slot_cells; z < -bounds.min_z / slot_cells; ++z)
        for (int x = bounds.min_x / slot_cells; x < bounds.max_x / slot_cells; ++x) {
            patches.push_back(patch({x, z, 0, 0, slot_cells - strip, slot_cells}, outdoors));
            patches.push_back(patch({x, z, slot_cells - strip, 0, strip, slot_cells, second_floor}, outdoors));
        }
    exterior.get("frame").get("cellUnitMetres").set("numerator", row::integer(1));
    auto field = exterior;
    field.set("id", row::text(second_floor));
    refresh_surface(document, exterior);
    refresh_surface(document, field);
    document.get("surfaces").elements().push_back(std::move(field));
}

void renew_digest(row& document, std::string_view floor) { refresh_surface(document, surface_named(document, floor)); }

row ground_strip(const row& sample) {
    auto document =
        row::read(R"({"formatVersion":9,"id":"ground-strip","bounds":{"minX":0,"minZ":-4,"maxX":3072,"maxZ":0},
        "tileSize":16,"terrain":{},"supportRecipe":"AuthoredBindingsV2","surfaces":[],"surfacePatches":[],
        "nativeAssets":[],"numericIdHighWaterMark":"0","resolverIdentity":{"payloadVersion":1,"resolverVersion":2}})");
    document.get("terrain") = sample.get("terrain");
    const auto& source_surfaces = sample.get("surfaces").elements();
    const auto exterior = std::ranges::find_if(
        source_surfaces, [](const row& surface) { return surface.get("id").text() == "exterior"; });
    if (exterior == source_surfaces.end())
        throw std::logic_error("The yard fixture needs its exterior");
    auto surface = *exterior;
    const auto outside = row::read(R"({"type":"space","id":"exterior","kind":1,"parent":null,"aliasOf":null,
                                     "domainTags":[],"walls":[],"portals":[],"links":[]})");
    auto& patches = document.get("surfacePatches").elements();
    std::vector<patch_digest> digests;
    for (int x = 0; x < 12; ++x) {
        auto made = patch({x, 0, 0, 0, slot_cells, 1}, outside);
        digests.push_back(digest_of(made, x, 0));
        patches.push_back(std::move(made));
    }
    digest_surface(surface, std::move(digests));
    document.get("surfaces").elements().push_back(std::move(surface));
    return document;
}

namespace {

row& exterior_origin(row& document) {
    auto& patches = document.get("surfacePatches").elements();
    const auto ours = std::ranges::find_if(patches, [](const auto& patch) {
        const auto& key = patch.get("key");
        return key.get("surfaceId").text() == "exterior" && key.get("slotX").text() == "0" &&
               key.get("slotZ").text() == "0";
    });
    if (ours == patches.end())
        throw std::logic_error("The ground edit needs the east exterior patch");
    return *ours;
}

constexpr int far_slot = 5;

struct edge_name {
    std::string_view id;
    std::string_view surface;
};

/// An edge of a patch in the cave, which takes its heights from that patch.
row cave_edge(const edge_name& name) {
    const auto corner = [&](int z) {
        auto vertex = row::read(R"({"vertex":{"surfaceId":"","address":{"x":"40","z":"","d":1}},"heightUnits":null})");
        vertex.get("vertex").set("surfaceId", row::text(name.surface));
        vertex.get("vertex").get("address").set("z", row::text(std::to_string(z)));
        return vertex;
    };
    auto chain = row::read(R"({"type":"chain","id":"","kind":0,"sourcePatch":{"surfaceId":"","slotX":"0","slotZ":"0"},
                               "vertices":[]})");
    chain.set("id", row::text(name.id));
    chain.get("sourcePatch").set("surfaceId", row::text(name.surface));
    chain.get("vertices").elements() = {corner(20), corner(24)};
    return chain;
}

std::vector<row>& records_of(row& document, std::string_view surface) {
    for (auto& patch : document.get("surfacePatches").elements()) {
        const auto& key = patch.get("key");
        if (key.get("surfaceId").text() == surface && key.get("slotX").text() == "0" && key.get("slotZ").text() == "0")
            return patch.get("records").elements();
    }
    throw std::logic_error("The yard fixture needs the first patch of each surface");
}

void feather_exterior(row& document) {
    using khaoz::worlddata::decode_base64;
    using khaoz::worlddata::encode_base64;
    auto& ours = exterior_origin(document);
    const auto typed = row_form::read_patch(ours.json());
    const auto rectangle = typed.data().rectangle;
    const auto x = static_cast<std::size_t>(13 - rectangle.min_x);
    const auto z = static_cast<std::size_t>(3 - rectangle.min_z);
    const auto cell = (z * static_cast<std::size_t>(rectangle.width) + x) * sizeof(surface_cell);
    std::vector<std::byte> cells;
    if (!decode_base64(ours.get("cells").text(), cells))
        throw std::logic_error("The paint edit needs valid packed cells");
    cells.at(cell + offsetof(surface_cell, flags)) ^= static_cast<std::byte>(cell_feather_overlay);
    ours.set("cells", row::text(encode_base64(cells)));
    renew_digest(document, outdoor_floor);
}

TEST_CASE("feathering one cell changes paint without changing ground or solid" *
          doctest::test_suite("map_random_contracts")) {
    const auto sample = row::read(map_prefab_inventory_trace::file("fixtures/map/maps/yard/whole.json"));
    const linked_prefabs prefabs;
    const auto* variant = prefabs.for_seed(1);
    REQUIRE(variant != nullptr);
    const world yard(sample, 1, variant);
    auto painted = yard.rows();
    feather_exterior(painted);
    const old_map before(yard.document(), variant->files);
    const old_map after(painted.json(), variant->files, before.models());
    CHECK(before.window({0, -1}) != after.window({0, -1}));

    folder_budget budget;
    const auto previous = convert_folder(before.map(), before.models(), budget, convert_work::write_only);
    const auto current = convert_folder(after.map(), after.models(), budget, convert_work::write_only);
    REQUIRE(std::holds_alternative<converted_folder>(previous));
    REQUIRE(std::holds_alternative<converted_folder>(current));
    const pages previous_pages(std::get<converted_folder>(previous).files, before.models());
    const pages current_pages(std::get<converted_folder>(current).files, after.models());
    const map_edit edit{
        "feather one cell", true, {{"Patch", "exterior/0/0", {digest_paint, digest_ground | digest_solid}}}};
    const auto failure = check_edit_digests(edit, previous_pages.edit_digests(), current_pages.edit_digests());
    CHECK_MESSAGE(!failure, (failure ? failure->detail : std::string{}));
}

} // namespace

void sculpt_ground(row& document, bool corner) {
    using khaoz::worlddata::decode_base64;
    using khaoz::worlddata::encode_base64;
    auto& ours = exterior_origin(document);
    const auto typed = row_form::read_patch(ours.json());
    const auto rectangle = typed.data().rectangle;
    const auto& frame = surface_named(document, outdoor_floor).get("frame");
    const auto metres = std::stoi(frame.get("cellUnitMetres").get("numerator").json());
    // With a patch for each square this is its last column, where the second floor begins.
    const auto x = std::min((corner ? 64 : 60) / metres, rectangle.min_x + rectangle.width - 1);
    const auto z = corner ? 0 : 16 / metres;
    const auto width = static_cast<std::size_t>(rectangle.width);
    const auto column = static_cast<std::size_t>(x - rectangle.min_x);
    const auto line = static_cast<std::size_t>(z - rectangle.min_z);
    const auto height = ((line + 1) * (width + 1) + column) * sizeof(std::int32_t);
    const auto cell = (line * width + column) * sizeof(surface_cell);
    std::vector<std::byte> heights, cells;
    if (!decode_base64(ours.get("heights").text(), heights) || !decode_base64(ours.get("cells").text(), cells))
        throw std::logic_error("The ground edit needs valid packed heights and cells");
    constexpr std::array little_endian_height{std::byte{32}, std::byte{}, std::byte{}, std::byte{}};
    for (std::size_t at = 0; at < little_endian_height.size(); ++at)
        heights.at(height + at) = little_endian_height[at];
    cells.at(cell + offsetof(surface_cell, flags)) ^= std::byte{1};
    ours.set("heights", row::text(encode_base64(heights)));
    ours.set("cells", row::text(encode_base64(cells)));

    renew_digest(document, outdoor_floor);
}

void add_editable_floor(row& document) {
    auto& surfaces = document.get("surfaces").elements();
    const auto exterior =
        std::ranges::find_if(surfaces, [](const auto& row) { return row.get("id").text() == "exterior"; });
    if (exterior == surfaces.end())
        throw std::logic_error("The floor fixture needs the exterior's frame");
    auto floor = *exterior;
    floor.set("id", row::text("editable-floor"));
    auto piece = patch({0, 0, 13, 3, 2, 1}, row::read("{}"));
    piece.get("records").elements().clear();
    piece.get("key").set("surfaceId", row::text("editable-floor"));
    const auto parsed = row_form::read_patch(piece.json());
    digest_surface(floor,
                   {{{"editable-floor", 0, 0}, std::get<khaoz::worlddata::digest256>(surface_patch_digest(parsed))}});
    auto pose = row::read(R"({"kind":"Surface","ownerId":"editable-floor",
        "transform":{"x":0,"y":-10,"z":0,"yawRadians":0,"scale":1}})");
    pose.set("sourceDigest", floor.get("semanticSha256"));
    surfaces.push_back(std::move(floor));
    document.get("surfacePatches").elements().push_back(std::move(piece));
    document.get("nativeResourceTransforms").elements().push_back(std::move(pose));
}

void part_outdoors(row& document, far_record beside) {
    auto& near = records_of(document, "exterior");
    const auto room =
        std::ranges::find_if(near, [](const row& record) { return record.get("type").text() == "space"; });
    if (room == near.end())
        throw std::logic_error("The yard fixture needs its outdoor room");
    const auto outdoors = std::move(*room);
    near.erase(room);
    auto far = patch({far_slot, 0, 0, 0, 2, 2}, outdoors);
    auto& records = far.get("records").elements();
    records.insert(records.begin(), outdoors);
    if (beside == far_record::chain) {
        records.push_back(cave_edge({"far-edge", "cave-floor"}));
    } else {
        near.push_back(cave_edge({"far-wall-lower", "cave-floor"}));
        records_of(document, "cave-ceiling").push_back(cave_edge({"far-wall-upper", "cave-ceiling"}));
        records.push_back(row::read(R"({"type":"strip","id":"far-wall",
            "lowerChain":{"id":"far-wall-lower","anchor":{"surfaceId":"exterior","slotX":"0","slotZ":"0"}},
            "upperChain":{"id":"far-wall-upper","anchor":{"surfaceId":"cave-ceiling","slotX":"0","slotZ":"0"}},
            "facing":2,"materialId":1})"));
    }
    document.get("surfacePatches").elements().push_back(std::move(far));
}

void follow_outdoors(row& document) {
    constexpr std::string_view old_name =
        R"({"id":"exterior","anchor":{"surfaceId":"exterior","slotX":"0","slotZ":"0"}})";
    const auto new_name = R"({"id":"exterior","anchor":{"surfaceId":"exterior","slotX":")" + std::to_string(far_slot) +
                          R"(","slotZ":"0"}})";
    auto text = document.json();
    for (auto at = text.find(old_name); at != std::string::npos; at = text.find(old_name, at + new_name.size()))
        text.replace(at, old_name.size(), new_name);
    document = row::read(text);
    for (auto& surface : document.get("surfaces").elements())
        refresh_surface(document, surface);
}

} // namespace map_random
