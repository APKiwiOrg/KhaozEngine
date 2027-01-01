#include "map_random_damage.hpp"

#include <algorithm>
#include <array>
#include <stdexcept>

namespace map_random {
namespace {

struct damage_type {
    std::string_view edit;
    std::string_view kind;
    damage_answer expected = damage_answer::dead_name;
    bool legacy_accepts_dead_name = false;
};

constexpr std::array<damage_type, 26> damage_types{{
    {"marker floor", "surface"},
    {"placement room", "record"},
    {"marker room", "record"},
    {"light owner", "placement"},
    {"roof link placement", "placement"},
    {"roof link room", "record"},
    {"roof link group", "roofGroup"},
    {"roof group room", "record"},
    {"roof placement", "placement"},
    {"water cover room", "record"},
    {"water cover anchor", "surface", damage_answer::dead_name, true},
    {"plant layer floor", "surface"},
    {"plant layer room", "record", damage_answer::dead_name, true},
    {"plant owner placement", "placement", damage_answer::dead_name, true},
    {"plant owner floor", "surface"},
    {"plant owner room", "record", damage_answer::dead_name, true},
    {"plant mask placement", "placement", damage_answer::dead_name, true},
    {"plant mask floor", "surface"},
    {"plant mask room", "record", damage_answer::dead_name, true},
    {"duplicate marker name", "", damage_answer::duplicate_marker},
    {"move building leaving its dependants", "", damage_answer::stranded_seat},
    {"transfer without source building", "", damage_answer::resting_transfer},
    {"transform without owner", "", damage_answer::resting_transform},
    {"retired attachment without owner", "", damage_answer::retired_attachment},
    {"move building off parent ground", "", damage_answer::off_ground},
    {"overlap two rooms", "", damage_answer::overlapping_rooms},
}};

row& named(row& array, std::string_view id) {
    const auto found =
        std::ranges::find_if(array.elements(), [&](const row& candidate) { return candidate.get("id").text() == id; });
    if (found == array.elements().end())
        throw std::logic_error("Missing row to damage");
    return *found;
}

row& first(row& owner, std::string_view list) { return owner.get(list).elements().at(0); }

row room_support(std::string_view id) {
    auto result = row::read(R"({"kind":"Space","spaceId":"missing","referenceY":0,"searchBelow":1,"searchAbove":2})");
    result.set("spaceId", row::text(id));
    return result;
}

row target_group(std::string_view id) {
    auto result = row::read(R"({"scope":"World","kind":"RoofGroup","id":"missing"})");
    result.set("id", row::text(id));
    return result;
}

void replace_plant_link(row& layer, std::size_t choice, std::string_view missing) {
    switch (choice) {
    case 11:
        layer.get("support").set("surfaceId", row::text(missing));
        break;
    case 12:
        layer.set("support", room_support(missing));
        break;
    case 13:
        first(layer, "ownerSupports").get("owner").set("id", row::text(missing));
        break;
    case 14:
        first(layer, "ownerSupports").get("support").set("surfaceId", row::text(missing));
        break;
    case 15:
        first(layer, "ownerSupports").set("support", room_support(missing));
        break;
    case 16:
        first(layer, "exceptionMasks").get("owner").set("id", row::text(missing));
        break;
    case 17:
        first(layer, "exceptionMasks").get("support").set("surfaceId", row::text(missing));
        break;
    case 18:
        first(layer, "exceptionMasks").set("support", room_support(missing));
        break;
    default:
        throw std::logic_error("Unknown plant damage");
    }
}

} // namespace

damaged_map damage(row document, std::uint64_t seed) {
    const auto choice = static_cast<std::size_t>(seed % damage_types.size());
    const auto& type = damage_types[choice];
    const auto missing = "unresolved/" + std::to_string(seed);
    auto& intent = document.get("buildingIntent");
    auto& bath_roof = named(intent.get("roofLinks"), "bath/roof-link");
    std::optional<std::pair<int, int>> probe;
    switch (choice) {
    case 0: {
        auto support = row::read(R"({"kind":"Surface","surfaceId":""})");
        support.set("surfaceId", row::text(missing));
        named(intent.get("markers"), "hearth").set("supportBinding", std::move(support));
        break;
    }
    case 1:
        named(document.get("placements"), "crate").get("supportBinding").set("spaceId", row::text(missing));
        break;
    case 2:
        named(intent.get("markers"), "hearth").get("supportBinding").set("spaceId", row::text(missing));
        break;
    case 3:
        named(intent.get("lights"), "sconce").get("owner").set("id", row::text(missing));
        break;
    case 4:
        bath_roof.get("roof").set("id", row::text(missing));
        break;
    case 5:
        first(bath_roof, "rooms").set("id", row::text(missing));
        break;
    case 6:
        bath_roof.get("groups").elements().push_back(target_group(missing));
        break;
    case 7:
        first(first(intent, "roofGroups"), "rooms").set("id", row::text(missing));
        break;
    case 8:
        first(intent, "roofs").set("id", row::text(missing));
        break;
    case 9:
        first(first(document.get("water"), "bodies"), "covers").set("id", row::text(missing));
        break;
    case 10:
        first(first(document.get("water"), "bodies"), "covers").get("anchor").set("surfaceId", row::text(missing));
        break;
    case 19: {
        auto& markers = intent.get("markers");
        named(markers, "well").set("name", row::text(named(markers, "hearth").get("name").text()));
        break;
    }
    case 20: {
        auto& position = named(document.get("prefabs").get("instances"), "a").get("transform").get("position");
        position.set("x", row::integer(26));
        position.set("z", row::integer(25));
        break;
    }
    case 21: {
        auto transfer =
            row::read(R"({"instanceId":"vanished-building","binding":{"child":{"kind":"Placement","key":"post"},
                                       "worldId":"","numericId":"9","removed":false},"retired":true})");
        transfer.get("binding").set("worldId", row::text(missing));
        document.get("prefabs").get("transfers").elements().push_back(std::move(transfer));
        break;
    }
    case 22: {
        auto& poses = document.get("nativeResourceTransforms").elements();
        auto transform = poses.front();
        transform.set("ownerId", row::text(missing));
        transform.set("transform", row::read(R"({"x":0,"y":0,"z":0,"yawRadians":0,"scale":1})"));
        poses.push_back(std::move(transform));
        break;
    }
    case 23: {
        auto attachment = row::read(R"({"placementId":"","resourceId":"glow-light",
                             "resourceSha256":"bf31fed63e085cf0238c94528de5cd48d5a0b9014d0cab129ef155528dbe3713",
                             "kind":"Light","children":[],"retired":true})");
        attachment.set("placementId", row::text(missing));
        document.get("prefabs").get("attachments").elements().push_back(std::move(attachment));
        break;
    }
    case 24: {
        auto& position = named(document.get("prefabs").get("instances"), "a").get("transform").get("position");
        position.set("x", row::integer(160));
        position.set("z", row::integer(160));
        auto& crate = named(document.get("placements"), "crate");
        crate.set("x", row::number(160.75));
        crate.set("z", row::number(158.875));
        auto& hearth = named(intent.get("markers"), "hearth").get("position");
        hearth.set("x", row::integer(161));
        hearth.set("z", row::number(159.125));
        probe.emplace(2, 2);
        break;
    }
    case 25: {
        auto& instances = document.get("prefabs").get("instances");
        named(instances, "a/b").get("transform") = named(instances, "a").get("transform");
        break;
    }
    default:
        replace_plant_link(first(document.get("foliage"), "layers"), choice, missing);
        break;
    }
    return {
        document.json(),           type.edit, type.kind, missing, type.expected, probe, type.legacy_accepts_dead_name,
        seed < damage_types.size()};
}

} // namespace map_random
