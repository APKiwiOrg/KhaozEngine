#include "map_random_mutations.hpp"

#include "map_random_ground.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>

namespace map_random {
namespace {

row& item(row& list, std::string_view id) {
    const auto found =
        std::ranges::find_if(list.elements(), [id](const row& candidate) { return candidate.get("id").text() == id; });
    if (found == list.elements().end())
        throw std::logic_error("Missing row for a planned fixture edit");
    return *found;
}

void forget(row& list, std::string_view id) {
    std::erase_if(list.elements(), [id](const row& value) { return value.get("id").text() == id; });
}

row& pose(row& document, std::string_view id) {
    auto& transforms = document.get("nativeResourceTransforms").elements();
    const auto found = std::ranges::find_if(transforms, [id](const row& candidate) {
        return candidate.get("ownerId").text() == id && candidate.get("kind").text() == "Surface";
    });
    if (found != transforms.end())
        return found->get("transform");
    auto new_row =
        row::read(R"({"kind":"Surface","ownerId":"","transform":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":1}})");
    new_row.set("ownerId", row::text(id));
    new_row.set("sourceDigest", item(document.get("surfaces"), id).get("semanticSha256"));
    return transforms.emplace_back(std::move(new_row)).get("transform");
}

map_edit edit_floor(row& document, std::size_t step) {
    auto& transform = pose(document, "editable-floor");
    if (step == 0) {
        transform.set("x", row::number(1.25));
        return describe(edit_kind::floor_horizontal);
    }
    transform.set("y", row::number(-9.25));
    return describe(edit_kind::floor_vertical);
}

map_edit edit_water(row& document, std::size_t step) {
    auto& bodies = document.get("water").get("bodies");
    auto& pool = item(bodies, "bath/pool-water");
    auto& rectangle = pool.get("domain").get("rects").elements().front();
    if (step == 0) {
        // The rotated NegativeZ rectangle straddles z=0 without moving its home.
        rectangle.set("minZ", row::text("-26"));
        return describe(edit_kind::pool_move);
    }
    if (step == 1) {
        pool.set("surfaceY", row::number(0.875));
        rectangle.set("maxZ", row::text("10"));
        return describe(edit_kind::pool_shape);
    }
    auto other = pool;
    other.set("id", row::text("outer-pool"));
    other.set("covers", row::read(R"([{"id":"exterior","anchor":{"surfaceId":"exterior","slotX":"0","slotZ":"0"}}])"));
    other.get("domain").get("rects") = row::read(R"([{"minX":"48","minZ":"21","maxX":"52","maxZ":"25"}])");
    bodies.elements().push_back(std::move(other));
    return describe(edit_kind::pool_add);
}

map_edit edit_plants(row& document, std::size_t step, bool distant_home) {
    auto& layer = document.get("foliage").get("layers").elements().front();
    if (step == 0) {
        auto mask = row::read(R"({"id":"cross-square-mask",
            "owner":{"scope":"World","kind":"Placement","id":"plant-mask-owner"},
            "support":{"kind":"Surface","surfaceId":"ledge"},
            "kind":"RoofAbove","footprint":{"minX":-3,"minZ":-1,"maxX":2,"maxZ":1}})");
        if (distant_home) {
            mask.get("footprint").set("minX", row::number(-65.5));
            mask.get("footprint").set("maxX", row::number(-60.5));
        }
        layer.get("exceptionMasks").elements().push_back(std::move(mask));
        return describe(edit_kind::mask_add);
    }
    if (step == 1) {
        auto& owner = item(document.get("placements"), "plant-mask-owner");
        owner.set("x", row::number(distant_home ? 58.5 : -2.5));
        return describe(edit_kind::mask_owner);
    }
    if (step == 2) {
        auto& mask = item(layer.get("exceptionMasks"), "cross-square-mask");
        if (distant_home) {
            mask.get("support").set("surfaceId", row::text("exterior"));
            return describe(edit_kind::mask_support);
        }
        auto& footprint = mask.get("footprint");
        footprint.set("minX", row::number(-2.75));
        footprint.set("maxX", row::number(4.25));
        return describe(edit_kind::mask_move);
    }
    layer.get("clearanceRules").elements().push_back(row::read(R"({"id":"fixture-clearance","assetId":"item",
        "kind":"RoofAbove","footprint":{"minX":-1,"minZ":-1,"maxX":1,"maxZ":1}})"));
    return describe(edit_kind::clearance_change);
}

map_edit edit_roofs(row& document, std::size_t step) {
    auto& links = document.get("buildingIntent").get("roofLinks");
    auto& bath = item(links, "bath/roof-link");
    if (step == 0) {
        bath.set("aboveY", row::number(1.75));
        return describe(edit_kind::roof_change);
    }
    if (step == 1) {
        auto copy = bath;
        copy.set("id", row::text("annex-link"));
        copy.get("roof").set("id", row::text("a/roof"));
        links.elements().push_back(std::move(copy));
        return describe(edit_kind::roof_add);
    }
    forget(links, "annex-link");
    return describe(edit_kind::roof_remove);
}

map_edit edit_light(row& document, std::size_t step) {
    auto& lights = document.get("buildingIntent").get("lights");
    if (step == 0) {
        document.get("placements").elements().push_back(row::read(R"({"id":"lamp-stand","kind":"item",
            "assetId":"item","x":62.5,"y":0,"z":-20,"yaw":0,"scale":1,"tags":[]})"));
        lights.elements().push_back(row::read(R"({"payloadVersion":1,"id":"cross-square-lamp",
            "owner":{"scope":"World","kind":"Placement","id":"lamp-stand"},
            "position":{"x":3,"y":2,"z":0},"colour":{"x":1,"y":1,"z":1},"intensity":1,
            "radius":8,"castShadows":false})"));
        return describe(edit_kind::lamp_add);
    }
    if (step == 1) {
        item(lights, "cross-square-lamp").get("position").set("x", row::number(5.5));
        return describe(edit_kind::lamp_move);
    }
    item(document.get("placements"), "lamp-stand").set("x", row::number(68.5));
    return describe(edit_kind::lamp_owner);
}

map_edit edit_placement(row& document, std::size_t step, bool near_border) {
    auto& placements = document.get("placements");
    if (step == 0) {
        auto stool = row::read(R"({"id":"edit-stool","kind":"item","assetId":"item",
            "x":22.5,"y":0,"z":-17,"yaw":0,"scale":1,"tags":[]})");
        if (near_border)
            stool.set("x", row::number(0.0625));
        placements.elements().push_back(std::move(stool));
        return describe(edit_kind::placement_add);
    }
    if (step == 1) {
        auto& stool = item(placements, "edit-stool");
        stool.set("y", row::number(0.875));
        stool.set("yaw", row::number(0.37));
        stool.set("scale", row::number(1.25));
        return describe(edit_kind::placement_shape);
    }
    forget(placements, "edit-stool");
    return describe(edit_kind::placement_remove);
}

map_edit edit_building(row& document, std::size_t step, bool near_border) {
    auto& instances = document.get("prefabs").get("instances");
    if (step == 0) {
        auto annex = item(instances, "tower");
        annex.set("id", row::text("draft-annex"));
        annex.set("removed", row::flag(false));
        auto& position = annex.get("transform").get("position");
        position.set("x", row::number(near_border ? 0.25 : 20.25));
        position.set("z", row::number(-30.125));
        auto& changes = annex.get("overrides").elements();
        changes.front().get("value").get("value").set("name", row::text("Annex entry"));
        auto& bindings = annex.get("bindings").get("entries").elements();
        std::int64_t number = 2000;
        for (auto& binding : bindings) {
            binding.set("worldId", row::text("draft-annex/" + binding.get("child").get("key").text()));
            binding.set("removed", row::flag(false));
            if (!binding.get("numericId").is_null())
                binding.set("numericId", row::text(std::to_string(++number)));
        }
        document.set("numericIdHighWaterMark", row::text(std::to_string(number)));
        instances.elements().push_back(std::move(annex));
        return describe(edit_kind::annex_add);
    }
    auto& annex = item(instances, "draft-annex");
    auto& changes = annex.get("overrides").elements();
    auto& bindings = annex.get("bindings").get("entries").elements();
    if (step == 1) {
        changes.push_back(row::read(R"({"type":"Add","child":{"kind":"Placement","key":"stool"},
            "value":{"type":"Placement","key":{"kind":"Placement","key":"stool"},
               "value":{"id":"stool","kind":"item","assetId":"item","x":2,"y":0,"z":-2,"yaw":0,"scale":1,"tags":[]},
               "localTransform":{"position":{"x":0,"y":0,"z":0},"yawRadians":0,"scale":1},
               "references":[]}})"));
        bindings.push_back(row::read(R"({"child":{"kind":"Placement","key":"stool"},
            "worldId":"draft-annex/stool","numericId":"2100","removed":false})"));
        document.set("numericIdHighWaterMark", row::text("2100"));
        return describe(edit_kind::child_add);
    }
    if (step == 2) {
        auto& placement = changes.back().get("value").get("value");
        placement.set("x", row::number(4.5));
        placement.set("yaw", row::number(0.4));
        return describe(edit_kind::child_move);
    }
    if (step == 3) {
        changes.pop_back();
        bindings.pop_back();
        return describe(edit_kind::child_remove);
    }
    forget(instances, "draft-annex");
    return describe(edit_kind::annex_remove);
}

} // namespace

std::size_t planned_edits(std::uint64_t seed) {
    constexpr std::array durations{2U, 2U, 3U, 4U, 3U, 3U, 3U, 5U};
    return durations[seed % durations.size()];
}

map_edit planned_edit(row& document, std::uint64_t seed, std::size_t edit) {
    switch (seed % 8) {
    case 0:
        return edit_floor(document, edit);
    case 1:
        sculpt_ground(document, edit != 0);
        return describe(edit == 0 ? edit_kind::ground_edge : edit_kind::ground_corner);
    case 2:
        return edit_water(document, edit);
    case 3:
        return edit_plants(document, edit, seed % 16 == 3);
    case 4:
        return edit_roofs(document, edit);
    case 5:
        return edit_light(document, edit);
    case 6:
        return edit_placement(document, edit, (seed / 8) % 2 == 0);
    case 7:
        return edit_building(document, edit, (seed / 8) % 2 == 0);
    default:
        throw std::logic_error("Unassigned fixture edit family");
    }
}

} // namespace map_random
