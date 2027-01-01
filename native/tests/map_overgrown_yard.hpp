#pragma once

#include "map_folder_copy.hpp"

#include "worlddata/map/canonical_text.hpp"

#include <initializer_list>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map::test_folder {

/// A rectangle of plants that an owner keeps away, with its corners as "x,z".
struct mask_row {
    std::string_view id, owner_kind, owner, floor, kind, minimum, maximum;
};
/// The floor on which an owner stands.
struct ground_row {
    std::string_view owner_kind, owner, floor;
};
/// The same for everything with one model. Without a tag it is for all of them.
struct rule_row {
    std::string_view id, model, tag, kind, minimum, maximum;
};

/// The yard with plants all around its buildings, which grow where its ledge is. That is beside the corner of four
/// squares, on both sides of x = 0 and north of z = 0.
class planted_yard {
  public:
    planted_yard& masks(std::initializer_list<mask_row> rows) {
        for (const auto& row : rows)
            add(masks_, R"({"id":")" + std::string(row.id) + "\"," + owner_of(row.owner_kind, row.owner) + "," +
                            on(row.floor) + area_of(row.kind, row.minimum, row.maximum) + "}");
        return *this;
    }
    planted_yard& grounds(std::initializer_list<ground_row> rows) {
        for (const auto& row : rows)
            add(grounds_, "{" + owner_of(row.owner_kind, row.owner) + "," + on(row.floor) + "}");
        return *this;
    }
    planted_yard& rules(std::initializer_list<rule_row> rows) {
        for (const auto& row : rows)
            add(rules_, R"({"id":")" + std::string(row.id) + R"(","assetId":")" + std::string(row.model) + "\"" +
                            (row.tag.empty() ? "" : R"(,"placementTag":")" + std::string(row.tag) + "\"") +
                            area_of(row.kind, row.minimum, row.maximum) + "}");
        return *this;
    }
    /// Whether plants keep away from solid things at all.
    planted_yard& solid_objects(bool on) {
        solid_objects_ = on;
        return *this;
    }

    [[nodiscard]] std::string text() const {
        const auto density = std::string(1365, '/') + "w==";
        std::string chunks;
        for (int z = 0; z < 5; ++z)
            for (int x = 1; x < 10; ++x)
                add(chunks, R"({"x":)" + std::to_string(x) + R"(,"z":)" + std::to_string(z) + R"(,"density":")" +
                                density + "\"}");
        const auto yard = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
        const auto layer = canonical_items(value_of(value_of(yard, "foliage"), "layers")).front();
        auto text = changed(yard, {value_of(layer, "chunks"), "[" + chunks + "]"});
        text = changed(std::move(text), {R"("originX":-4,"originZ":-4,)", R"("originX":-36,"originZ":-32,)"});
        text = changed(std::move(text), {R"("width":32,"depth":16)", R"("width":320,"depth":160)"});
        text = changed(std::move(text), {R"("doorClearance":0)", R"("doorClearance":1)"});
        text = changed(std::move(text), {R"("clearanceRules":[])", R"("clearanceRules":[)" + rules_ + "]"});
        text = changed(std::move(text), {R"("ownerSupports":[])", R"("ownerSupports":[)" + grounds_ + "]"});
        text = changed(std::move(text), {R"("exceptionMasks":[])", R"("exceptionMasks":[)" + masks_ + "]"});
        if (solid_objects_)
            text = changed(std::move(text), {R"("excludeSolidObjects":false)", R"("excludeSolidObjects":true)"});
        // The one object on the ledge gets a mark, by which a rule can mean it.
        const auto post = canonical_items(value_of(yard, "placements")).back();
        REQUIRE(value_of(post, "id") == "\"post\"");
        return changed(std::move(text), {post, changed(std::string(post), {R"("tags":[])", R"("tags":["first"])"})});
    }

  private:
    static void add(std::string& rows, const std::string& row) { rows.append(rows.empty() ? "" : ",").append(row); }
    static std::string owner_of(std::string_view kind, std::string_view id) {
        return R"("owner":{"scope":"World","kind":")" + std::string(kind) + R"(","id":")" + std::string(id) + "\"}";
    }
    static std::string on(std::string_view floor) {
        return R"("support":{"kind":"Surface","surfaceId":")" + std::string(floor) + "\"}";
    }
    static std::string area_of(std::string_view kind, std::string_view minimum, std::string_view maximum) {
        const auto corner = [](std::string_view name, std::string_view at) {
            const auto comma = at.find(',');
            return "\"" + std::string(name) + "X\":" + std::string(at.substr(0, comma)) + ",\"" + std::string(name) +
                   "Z\":" + std::string(at.substr(comma + 1));
        };
        return R"(,"kind":")" + std::string(kind) + R"(","footprint":{)" + corner("min", minimum) + "," +
               corner("max", maximum) + "}";
    }

    std::string masks_, grounds_, rules_;
    bool solid_objects_ = true;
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

/// What makes room in the yard with plants everywhere. A test can leave a part out.
struct yard_clearing {
    bool masks = true;
    bool solid_objects = true;
};

/// The yard with masks and grounds for each kind of thing that can have one. A mask and a rule reach far into the
/// square beside the one of their object, and three masks belong to a floor of the whole map. A second layer has
/// nothing of its own, and it meets the objects that have a rule in the first one.
inline std::string overgrown_yard(const yard_clearing& clearing = {}) {
    planted_yard yard;
    if (clearing.masks)
        yard.masks({{"a-deck", "Placement", "b/deck", "exterior", "RoofAbove", "-16,-1", "-8,1"},
                    {"b-ledge", "Surface", "ledge", "ledge", "Solid", "-3,-3", "-1,-2"},
                    {"c-near", "Surface", "exterior", "ledge", "Door", "1,-3", "2,-2"},
                    {"d-far", "Surface", "exterior", "exterior", "Solid", "20,-20", "21,-19"},
                    {"e-post", "Placement", "post", "ledge", "RoofAbove", "10,-2", "60,1"},
                    {"f-pool", "Surface", "bath/pool-floor", "bath/pool-floor", "Solid", "5,-6", "6,-5"},
                    {"g-water", "Record", "bath/pool", "exterior", "Solid", "-1,-1", "1,1"},
                    {"h-room", "Record", "b/room", "exterior", "RoofAbove", "-40,-1", "1,1"},
                    {"i-well", "Marker", "well", "exterior", "Solid", "-1,-1", "1,1"},
                    {"j-hearth", "Marker", "hearth", "ledge", "Solid", "-1,-1", "1,1"},
                    {"k-alone", "Surface", "exterior", "ledge", "Solid", "-20,2", "-19,3"},
                    {"l-ledge", "Surface", "ledge", "ledge", "RoofAbove", "30,-20", "34,-12"}});
    yard.grounds({{"Placement", "a/roof", "exterior"},
                  {"Placement", "b/deck", "exterior"},
                  {"Placement", "b/item", "exterior"},
                  {"Placement", "b/roof", "exterior"},
                  {"Placement", "bath/roof", "exterior"},
                  {"Placement", "crate", "exterior"},
                  {"Placement", "post", "ledge"},
                  {"Placement", "tower/roof", "exterior"},
                  {"Surface", "bath/pool-floor", "exterior"},
                  {"Surface", "exterior", "ledge"},
                  {"Surface", "ledge", "exterior"},
                  {"Record", "b/room", "exterior"},
                  {"Record", "bath/pool", "exterior"},
                  {"Marker", "well", "exterior"}});
    yard.rules({{"item", "item", "first", "Solid", "-0.5,-0.5", "0.5,0.5"},
                {"roof", "roof", "", "RoofAbove", "-45,-1", "12,1"}});
    auto text = yard.solid_objects(clearing.solid_objects).text();
    const std::string moss(canonical_items(value_of(value_of(text, "foliage"), "layers")).front());
    auto fern = changed(moss, {R"("id":"moss")", R"("id":"fern")"});
    for (const std::string_view list : {"clearanceRules", "exceptionMasks", "ownerSupports"})
        fern = changed(fern, {value_of(fern, list), "[]"});
    return changed(std::move(text), {moss, fern + "," + moss});
}

} // namespace khaoz::worlddata::map::test_folder
