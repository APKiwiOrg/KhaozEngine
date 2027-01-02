#include "map_random_shapes.hpp"

#include "map_random_rows.hpp"
#include "worlddata/map/scene_generation.hpp"

#include <array>
#include <initializer_list>
#include <set>
#include <string_view>

namespace map_random {
namespace {

using namespace khaoz::worlddata::map;

const row::list empty_rows;

const row::list& entries(const row& owner, std::string_view key) {
    const auto* found = owner.find(key);
    return found && !found->is_null() ? found->elements() : empty_rows;
}

void append(std::string& text, const row* value) {
    if (value)
        text.append(value->json());
    text.push_back('\n');
}

void fields(std::string& text, const row& source, std::initializer_list<std::string_view> members) {
    for (const auto member : members)
        append(text, source.find(member));
}

std::string name(std::string_view kind, std::string_view id) { return std::string(kind).append(":").append(id); }

void placement_fields(std::string& text, const row& value) {
    fields(text, value, {"x", "y", "z", "yaw", "scale", "assetId", "supportBinding"});
}

bool shapes_child(std::string_view kind) {
    return kind == "Placement" || kind == "Surface" || kind == "Record" || kind == "WaterBody" || kind == "WaterMedium";
}

void instance_fields(std::string& text, const row& value) {
    fields(text, value, {"resourceId", "transform", "parentSpace"});
    for (const auto& binding : entries(value.get("bindings"), "entries")) {
        const auto& child = binding.get("child");
        if (shapes_child(child.get("kind").text()))
            fields(text, binding, {"child", "worldId", "removed"});
    }
    for (const auto& change : entries(value, "overrides")) {
        const auto& child = change.get("child");
        if (!shapes_child(child.get("kind").text()))
            continue;
        fields(text, change, {"type", "child", "transform", "assetId"});
        if (const auto* added = change.find("value")) {
            fields(text, *added, {"localTransform", "references", "anchor", "surface", "patches"});
            if (const auto* detail = added->find("value")) {
                if (child.get("kind").text() == "Placement")
                    placement_fields(text, *detail);
                else
                    append(text, detail);
            }
        }
    }
}

void own_poses(shape_index& shapes, const row& document) {
    const auto translate = [](std::string_view kind) -> std::string_view {
        if (kind == "WaterBody")
            return "water";
        if (kind == "Placement")
            return "placement";
        if (kind == "Light")
            return "light";
        if (kind == "Record")
            return "record";
        return "surface";
    };
    for (const auto& pose : entries(document, "nativeResourceTransforms")) {
        const auto kind = pose.get("kind").text();
        if (kind == "WaterBody" || kind == "Placement" || kind == "Light" || kind == "Record" || kind == "Surface")
            append(shapes[name(translate(kind), pose.get("ownerId").text())], pose.find("transform"));
    }
}

std::optional<effective_transform> floor_pose(const scene_generation& scene, std::string_view id) {
    const scene_dependency_key target{"Surface", id};
    if (const auto authored = scene.native().poses.find(target); authored != scene.native().poses.end())
        return authored->second->pose;
    if (const auto posed = scene.contents().poses.find(target); posed != scene.contents().poses.end())
        return posed->second;
    return {};
}

void append_floor(std::string& shape, const scene_generation& scene, std::string_view id) {
    if (const auto pose = floor_pose(scene, id)) {
        shape.append(id).push_back('\n');
        for (auto value : {pose->x, pose->y, pose->z, pose->yaw_radians, pose->scale}) {
            const auto component = row::number(value);
            append(shape, &component);
        }
    }
}

void child_dependencies(shape_index& shapes, const scene_generation& scene) {
    for (const auto& entry : scene.contents().owners) {
        const auto& rows = entry.second;
        std::string key_of_shape;
        if (rows.instance)
            key_of_shape = name("instance", rows.instance->id);
        else if (rows.placement)
            key_of_shape = name("placement", rows.placement->id);
        else
            continue;
        auto& shape = shapes[key_of_shape];
        std::set<std::string_view, ordinal_less> possible_floors, chains;
        for (const auto key : rows.resources) {
            if (key.kind != "Record")
                continue;
            const auto found = scene.contents().rows.find(key);
            if (found == scene.contents().rows.end())
                continue;
            for (const auto dependency : found->second.dependencies) {
                if (dependency.kind == "Surface")
                    possible_floors.insert(dependency.id);
                if (dependency.kind == "Record" && scene.native().records.contains(dependency.id))
                    chains.insert(dependency.id);
            }
        }
        for (const auto floor : possible_floors)
            append_floor(shape, scene, floor);
        for (const auto chain : chains)
            if (const auto found = shapes.find(name("record", chain)); found != shapes.end())
                shape.append(found->second);
    }
}

} // namespace

shape_index authored_shapes(const row& document, const scene_generation& scene) {
    shape_index result;
    for (const auto& value : entries(document, "placements"))
        placement_fields(result[name("placement", value.get("id").text())], value);
    for (const auto& value : entries(document.get("prefabs"), "instances"))
        instance_fields(result[name("instance", value.get("id").text())], value);
    for (const auto& attachment : entries(document.get("prefabs"), "attachments")) {
        if (attachment.get("kind").text() == "Support")
            fields(result[name("placement", attachment.get("placementId").text())], attachment,
                   {"resourceId", "resourceSha256", "retired", "children"});
    }
    for (const auto& value : entries(document.get("buildingIntent"), "lights"))
        append(result[name("light", value.get("id").text())], &value);
    if (const auto* water = document.find("water"))
        for (const auto& value : entries(*water, "bodies"))
            fields(result[name("water", value.get("id").text())], value, {"surfaceY", "medium", "domain", "covers"});
    own_poses(result, document);
    for (const auto& patch : entries(document, "surfacePatches")) {
        const auto& anchor = patch.get("key");
        const auto id = anchor.get("surfaceId").text();
        auto key = name("patch", id) + "[" + anchor.get("surfaceId").json() + "," + anchor.get("slotX").json() + "," +
                   anchor.get("slotZ").json() + "]";
        auto& patch_shape = result[std::move(key)];
        fields(patch_shape, patch,
               {"cellMinX", "cellMinZ", "width", "depth", "presence", "heights", "cells", "cornerDependencies",
                "edgeSubdivisions"});
        append_floor(patch_shape, scene, id);
        for (const auto& record : entries(patch, "records")) {
            auto& shape = result[name("record", record.get("id").text())];
            append(shape, &record);
            for (const auto& vertex : entries(record, "vertices"))
                if (const auto* point = vertex.find("vertex"))
                    append_floor(shape, scene, point->get("surfaceId").text());
        }
    }
    for (const auto& patch : entries(document, "surfacePatches"))
        for (const auto& record : entries(patch, "records")) {
            auto& shape = result[name("record", record.get("id").text())];
            for (const auto member : {"lowerChain", "upperChain", "bandBottom", "bandTop"})
                if (const auto* chain = record.find(member); chain && !chain->is_null())
                    if (const auto target = result.find(name("record", chain->get("id").text()));
                        target != result.end())
                        shape.append(target->second);
        }
    child_dependencies(result, scene);
    return result;
}

reach_changes compare_reach(const shape_index& before_shapes, const incoming_index& before,
                            const shape_index& after_shapes, const incoming_index& after, bool reach_changed) {
    reach_changes result;
    bool received_change = false;
    for (const auto& [key, digest] : before) {
        const auto light = key.starts_with("light:");
        const auto after_row = after.find(key);
        if (after_row == after.end()) {
            received_change |= !light;
            continue;
        }
        const auto old_shape = before_shapes.find(key);
        const auto new_shape = after_shapes.find(key);
        if (old_shape == before_shapes.end() || new_shape == after_shapes.end())
            continue;
        const auto changed = old_shape->second != new_shape->second;
        const auto digest_changed = digest != after_row->second;
        result.stale_thing += changed && !digest_changed;
        if (!changed && digest_changed)
            ++result.extra_things[key.substr(0, key.find(':'))];
        received_change |= changed && !light;
    }
    for (const auto& entry : after)
        received_change |= !entry.first.starts_with("light:") && !before.contains(entry.first);
    result.stale_reach = received_change && !reach_changed;
    result.extra_reach = !received_change && reach_changed;
    return result;
}

} // namespace map_random
