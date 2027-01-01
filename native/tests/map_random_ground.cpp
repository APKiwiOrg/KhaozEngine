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

struct patch_extent {
    int slot_x;
    int slot_z;
    int x;
    int z;
    int width;
    int depth;
};

row patch_key(int x, int z) {
    auto key = row::read(R"({"surfaceId":"exterior","slotX":"0","slotZ":"0"})");
    key.set("slotX", row::text(std::to_string(x)));
    key.set("slotZ", row::text(std::to_string(z)));
    return key;
}

row footprint(const patch_extent& area) {
    auto record = row::read(R"({"type":"footprint","id":"exterior-domain","space":{"id":"exterior",
        "anchor":{"surfaceId":"exterior","slotX":"0","slotZ":"0"}},"lattice":{},"slotCells":[],
        "lower":{"kind":0,"surfaceId":"exterior","opening":null},"upper":{"kind":3,"surfaceId":null,"opening":null}})");
    if (area.slot_x != 0 || area.slot_z != 0)
        record.set("id",
                   row::text("exterior-domain/" + std::to_string(area.slot_x) + "/" + std::to_string(area.slot_z)));
    record.set("lattice", patch_key(area.slot_x, area.slot_z));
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
    result.set("key", patch_key(area.slot_x, area.slot_z));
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
    if (area.slot_x == 0 && area.slot_z == 0)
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

void refresh_exterior(row& document) {
    auto& patches = document.get("surfacePatches").elements();
    std::vector<patch_digest> digests;
    for (const auto& patch : patches) {
        if (patch.get("key").get("surfaceId").text() != "exterior")
            continue;
        const auto parsed = row_form::read_patch(patch.json());
        const auto key = parsed.data().key;
        digests.push_back({{"exterior", key.slot_x, key.slot_z},
                           std::get<khaoz::worlddata::digest256>(surface_patch_digest(parsed))});
    }
    auto& surfaces = document.get("surfaces").elements();
    const auto surface =
        std::ranges::find_if(surfaces, [](const auto& row) { return row.get("id").text() == "exterior"; });
    if (surface == surfaces.end())
        throw std::logic_error("The ground edit needs the exterior surface");
    digest_surface(*surface, std::move(digests));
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
    refresh_exterior(document);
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
    const auto x = corner ? 16 : 15;
    const auto z = corner ? 0 : 4;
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

    refresh_exterior(document);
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

} // namespace map_random
