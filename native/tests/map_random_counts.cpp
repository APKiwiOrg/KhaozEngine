#include "map_random_counts.hpp"

#include <algorithm>
#include <array>
#include <initializer_list>
#include <string_view>

namespace map_random {
namespace {

bool flag(const row& value, std::string_view name) {
    const auto* field = value.find(name);
    return field != nullptr && field->enabled();
}

void lists(const row& object, std::initializer_list<std::string_view> names, counters& counts) {
    for (const auto name : names)
        counts[name] += object.get(name).elements().size();
}

void count_buildings(const row& document, counters& counts) {
    const auto& prefabs = document.get("prefabs");
    lists(prefabs, {"instances", "transfers", "attachments"}, counts);
    for (const auto& instance : prefabs.get("instances").elements()) {
        ++counts[flag(instance, "removed") ? "removedBuildings" : "liveBuildings"];
        for (const auto& binding : instance.get("bindings").get("entries").elements())
            if (flag(binding, "removed") || flag(instance, "removed"))
                ++counts["keptBindings"];
    }
    for (const auto& transfer : prefabs.get("transfers").elements())
        if (flag(transfer, "retired"))
            ++counts["retiredTransfers"];
    for (const auto& attachment : prefabs.get("attachments").elements())
        if (flag(attachment, "retired"))
            ++counts["retiredAttachments"];
}

void count_records(const row& document, counters& counts) {
    constexpr std::array<std::string_view, 7> record_types{"space",     "chain", "strip",  "portal",
                                                           "footprint", "prism", "opening"};
    for (const auto& patch : document.get("surfacePatches").elements()) {
        for (const auto& record : patch.get("records").elements()) {
            const auto type = std::ranges::find(record_types, record.get("type").text());
            if (type != record_types.end())
                ++counts[*type];
        }
    }
}

} // namespace

void count_rows(const row& document, counters& counts) {
    lists(document, {"surfaces", "surfacePatches", "placements", "spawns", "playerSpawns", "regions"}, counts);
    const auto& intent = document.get("buildingIntent");
    lists(intent, {"storeys", "roofs", "roofLinks", "roofGroups", "lights", "markers"}, counts);
    const auto& instances = document.get("prefabs").get("instances").elements();
    const auto removed = std::ranges::find_if(instances, [](const row& instance) {
        return instance.get("id").text() == "tower" && flag(instance, "removed");
    });
    if (removed != instances.end() && std::ranges::any_of(intent.get("roofs").elements(), [](const row& roof) {
            return roof.get("id").text() == "tower/roof";
        }))
        ++counts["keptNameReferenced"];
    for (const auto& light : intent.get("lights").elements())
        ++counts[light.get("owner").is_null() ? "unownedLights" : "ownedLights"];
    for (const auto& body : document.get("water").get("bodies").elements()) {
        ++counts["waterBodies"];
        const auto& covers = body.get("covers").elements();
        counts["waterCovers"] += covers.size();
        for (const auto& cover : covers) {
            if (cover.get("id").text() == "atrium/room-support/room")
                ++counts["modelRoomAnchor"];
            if (cover.get("id").text().ends_with("/upper-room")) {
                const auto exact = cover.get("anchor").get("surfaceId").text().ends_with("/upper-floor");
                ++counts[exact ? "trueBuildingAnchor" : "otherFloorAnchor"];
            }
        }
    }
    for (const auto& layer : document.get("foliage").get("layers").elements())
        lists(layer, {"ownerSupports", "exceptionMasks", "chunks"}, counts);
    for (const auto& placement : document.get("placements").elements())
        if (placement.get("assetId").text() == "beam-deck")
            ++counts["modelSupportOnMapFloor"];
    count_buildings(document, counts);
    count_records(document, counts);
}

} // namespace map_random
