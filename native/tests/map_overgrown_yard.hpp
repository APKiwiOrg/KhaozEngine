#pragma once

#include "map_folder_copy.hpp"

#include "worlddata/map/canonical_text.hpp"

#include <string>
#include <string_view>

namespace khaoz::worlddata::map::test_folder {

/// What makes room in the yard with plants everywhere. A test can leave a part out.
struct yard_clearing {
    bool masks = true;
    bool solid_objects = true;
};

/// A map in which the ledge of the yard is turned and three times as large.
inline std::string with_turned_ledge(std::string text) {
    std::string digest;
    for (const auto floor : canonical_items(value_of(text, "surfaces")))
        if (value_of(floor, "id") == "\"ledge\"")
            digest = value_of(floor, "semanticSha256");
    constexpr std::string_view next = R"({"kind":"Surface","ownerId":"prefab/b/Surface/)";
    const auto row =
        R"({"kind":"Surface","ownerId":"ledge","transform":{"x":-1,"y":0,"z":-2,"yawRadians":0.5,"scale":3},)"
        R"("sourceDigest":)" +
        digest + "},";
    return changed(std::move(text), {next, row + std::string(next)});
}

/// The yard with plants around all its buildings, with masks and grounds for each kind of thing that can have one. A
/// mask and a rule reach far into the square beside the one of their object, and three masks belong to a floor of the
/// whole map.
inline std::string overgrown_yard(const yard_clearing& clearing = {}) {
    std::string masks, grounds, chunks;
    const auto owner_of = [](std::string_view kind, std::string_view id) {
        return std::string(R"("owner":{"scope":"World","kind":")").append(kind).append(R"(","id":")").append(id) +
               "\"}";
    };
    const auto on = [](std::string_view floor) {
        return std::string(R"(,"support":{"kind":"Surface","surfaceId":")").append(floor).append("\"}");
    };
    struct mask_row {
        std::string_view id, owner_kind, owner, floor, kind, minimum, maximum;
    };
    for (const auto& row :
         {mask_row{"a-deck", "Placement", "b/deck", "exterior", "RoofAbove", "-16,-1", "-8,1"},
          mask_row{"b-ledge", "Surface", "ledge", "ledge", "Solid", "-3,-3", "-1,-2"},
          mask_row{"c-near", "Surface", "exterior", "ledge", "Door", "1,-3", "2,-2"},
          mask_row{"d-far", "Surface", "exterior", "exterior", "Solid", "20,-20", "21,-19"},
          mask_row{"e-post", "Placement", "post", "ledge", "RoofAbove", "10,-2", "60,1"},
          mask_row{"f-pool", "Surface", "bath/pool-floor", "bath/pool-floor", "Solid", "5,-6", "6,-5"},
          mask_row{"g-water", "Record", "bath/pool", "exterior", "Solid", "-1,-1", "1,1"},
          mask_row{"h-room", "Record", "b/room", "exterior", "RoofAbove", "-40,-1", "1,1"},
          mask_row{"i-well", "Marker", "well", "exterior", "Solid", "-1,-1", "1,1"},
          mask_row{"j-hearth", "Marker", "hearth", "ledge", "Solid", "-1,-1", "1,1"},
          mask_row{"k-alone", "Surface", "exterior", "ledge", "Solid", "-20,2", "-19,3"},
          mask_row{"l-ledge", "Surface", "ledge", "ledge", "RoofAbove", "30,-20", "34,-12"}}) {
        const auto corner = [](std::string_view name, std::string_view at) {
            const auto comma = at.find(',');
            return "\"" + std::string(name) + "X\":" + std::string(at.substr(0, comma)) + ",\"" + std::string(name) +
                   "Z\":" + std::string(at.substr(comma + 1));
        };
        masks.append(masks.empty() ? "" : ",").append(R"({"id":")").append(row.id).append("\",");
        masks.append(owner_of(row.owner_kind, row.owner)).append(on(row.floor)).append(R"(,"kind":")");
        masks.append(row.kind).append(R"(","footprint":{)").append(corner("min", row.minimum)).append(",");
        masks.append(corner("max", row.maximum)).append("}}");
    }
    struct ground_row {
        std::string_view owner_kind, owner, floor;
    };
    for (const auto& row :
         {ground_row{"Placement", "a/roof", "exterior"}, ground_row{"Placement", "b/deck", "exterior"},
          ground_row{"Placement", "b/item", "exterior"}, ground_row{"Placement", "b/roof", "exterior"},
          ground_row{"Placement", "bath/roof", "exterior"}, ground_row{"Placement", "crate", "exterior"},
          ground_row{"Placement", "post", "ledge"}, ground_row{"Placement", "tower/roof", "exterior"},
          ground_row{"Surface", "bath/pool-floor", "exterior"}, ground_row{"Surface", "exterior", "ledge"},
          ground_row{"Surface", "ledge", "exterior"}, ground_row{"Record", "b/room", "exterior"},
          ground_row{"Record", "bath/pool", "exterior"}, ground_row{"Marker", "well", "exterior"}})
        grounds.append(grounds.empty() ? "{" : ",{")
            .append(owner_of(row.owner_kind, row.owner))
            .append(on(row.floor) + "}");
    const auto density = std::string(1365, '/') + "w==";
    for (int z = 0; z < 5; ++z)
        for (int x = 1; x < 10; ++x)
            chunks.append(chunks.empty() ? "" : ",")
                .append(R"({"x":)" + std::to_string(x) + R"(,"z":)" + std::to_string(z))
                .append(R"(,"density":")" + density + "\"}");
    constexpr std::string_view rules =
        R"({"id":"item","assetId":"item","placementTag":"first","kind":"Solid","footprint":{"minX":-0.5,"minZ":-0.5,"maxX":0.5,"maxZ":0.5}},)"
        R"({"id":"roof","assetId":"roof","kind":"RoofAbove","footprint":{"minX":-45,"minZ":-1,"maxX":12,"maxZ":1}})";

    const auto yard = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
    const auto layer = canonical_items(value_of(value_of(yard, "foliage"), "layers")).front();
    auto text = changed(yard, {value_of(layer, "chunks"), "[" + chunks + "]"});
    text = changed(std::move(text), {R"("originX":-4,"originZ":-4,)", R"("originX":-36,"originZ":-32,)"});
    text = changed(std::move(text), {R"("width":32,"depth":16)", R"("width":320,"depth":160)"});
    text = changed(std::move(text), {R"("clearanceRules":[])", "\"clearanceRules\":[" + std::string(rules) + "]"});
    text = changed(std::move(text), {R"("ownerSupports":[])", R"("ownerSupports":[)" + grounds + "]"});
    // An object on the ledge, where plants really grow, comes under the rule too.
    const auto post = canonical_items(value_of(yard, "placements")).back();
    REQUIRE(value_of(post, "id") == "\"post\"");
    text = changed(std::move(text), {post, changed(std::string(post), {R"("tags":[])", R"("tags":["first"])"})});
    if (clearing.masks)
        text = changed(std::move(text), {R"("exceptionMasks":[])", R"("exceptionMasks":[)" + masks + "]"});
    if (clearing.solid_objects)
        text = changed(std::move(text), {R"("excludeSolidObjects":false)", R"("excludeSolidObjects":true)"});
    text = changed(std::move(text), {R"("doorClearance":0)", R"("doorClearance":1)"});
    // A layer with nothing of its own meets the objects that have a rule in the other one.
    const std::string moss(canonical_items(value_of(value_of(text, "foliage"), "layers")).front());
    auto fern = changed(moss, {R"("id":"moss")", R"("id":"fern")"});
    for (const std::string_view list : {"clearanceRules", "exceptionMasks", "ownerSupports"})
        fern = changed(fern, {value_of(fern, list), "[]"});
    return changed(std::move(text), {moss, fern + "," + moss});
}

} // namespace khaoz::worlddata::map::test_folder
