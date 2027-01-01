#include "map_random_assets.hpp"

#include "map_prefab_inventory_trace.hpp"
#include "map_random_rows.hpp"
#include "worlddata/map/asset_reference.hpp"
#include "worlddata/map/building_records.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include <algorithm>
#include <filesystem>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace map_random {
namespace {

using khaoz::worlddata::sha256;
using khaoz::worlddata::map::asset_reference;
using khaoz::worlddata::map::hex_text;
using khaoz::worlddata::map::prefab_reference;

constexpr std::string_view outside_floor = "prefab/a/Surface/deck%2Fdeck-support%2Ffloor";

row fixture(std::string_view name) {
    const auto path = std::filesystem::path("fixtures/map/maps/yard/assets") / name;
    return row::read(map_prefab_inventory_trace::file(path));
}

std::string digest(std::string_view bytes) { return hex_text(sha256(std::as_bytes(std::span(bytes)))); }

row& child(row& prefab, std::string_view key) {
    auto& children = prefab.get("children").elements();
    const auto found =
        std::ranges::find_if(children, [&](const row& value) { return value.get("key").get("key").text() == key; });
    if (found == children.end())
        throw std::logic_error("Prefab variant needs fixture child");
    return *found;
}

row reference(std::string_view path, prefab_reference value) {
    auto result = row::read(R"({"path":"","target":{"scope":"","kind":"","id":""}})");
    result.set("path", row::text(path));
    auto& target = result.get("target");
    target.set("scope", row::text(value.scope));
    target.set("kind", row::text(value.kind));
    target.set("id", row::text(value.id));
    return result;
}

void world_chain(row& prefab, std::string_view floor, bool far_points) {
    auto& chain = child(prefab, "door-bottom");
    auto& points = chain.get("value").get("vertices").elements();
    auto& references = chain.get("references").elements();
    for (std::size_t index = 0; index < points.size(); ++index) {
        auto& vertex = points[index].get("vertex");
        vertex.set("surfaceId", row::text(floor));
        if (far_points) {
            vertex.get("address").set("x", row::text(std::to_string(static_cast<int>(index) - 10)));
            vertex.get("address").set("d", row::integer(1));
        }
        references[index + 1] =
            reference("/value/vertices/" + std::to_string(index) + "/vertex/surfaceId", {"World", "Surface", floor});
    }
}

void chain_with_outside_points(row& prefab) { world_chain(prefab, outside_floor, false); }

void chain_on_overlapping_names(row& prefab) { world_chain(prefab, "stage/alias/deck-support/floor", true); }

void strip_with_outside_chains(row& prefab) {
    auto& strip = child(prefab, "room-portal");
    auto value = row::read(R"({"type":"strip","id":"room-portal","lowerChain":{"id":"a/door-bottom",
                                "anchor":{"surfaceId":"","slotX":"0","slotZ":"0"}},"upperChain":{
                                "id":"a/door-top","anchor":{"surfaceId":"","slotX":"0","slotZ":"0"}},"facing":0,"materialId":1})");
    for (const auto* member : {"lowerChain", "upperChain"})
        value.get(member).get("anchor").set("surfaceId", row::text(outside_floor));
    strip.set("value", std::move(value));
    strip.get("references").elements() = {
        reference("/anchor/surfaceId", {"Local", "Surface", "floor"}),
        reference("/value/lowerChain/anchor/surfaceId", {"World", "Surface", outside_floor}),
        reference("/value/lowerChain/id", {"World", "Record", "a/door-bottom"}),
        reference("/value/upperChain/anchor/surfaceId", {"World", "Surface", outside_floor}),
        reference("/value/upperChain/id", {"World", "Record", "a/door-top"}),
    };
}

row& resource_named(row& manifest, std::string_view id) {
    auto& resources = manifest.get("resources").elements();
    const auto found = std::ranges::find_if(
        resources, [&](const auto& resource) { return resource.get("reference").get("id").text() == id; });
    if (found == resources.end())
        throw std::logic_error("Missing fixture resource declaration");
    return *found;
}

void pin_resource(row& resource, const asset_reference& value) {
    auto& pin = resource.get("reference");
    pin.set("id", row::text(value.id));
    pin.set("path", row::text(value.path));
    pin.set("sha256", row::text(value.sha256));
}

void add_room_model(row& manifest, row deck, std::vector<asset_file>& files) {
    auto support = fixture("deck-support");
    auto& patch = support.get("patches").elements().front();
    patch.get("records").elements().push_back(row::read(
        R"({"type":"space","id":"room","kind":2,"parent":{"id":"exterior",
           "anchor":{"surfaceId":"exterior","slotX":"0","slotZ":"0"}},"aliasOf":null,
           "domainTags":[],"walls":[],"portals":[],"links":[]})"));
    patch.get("records").elements().push_back(row::read(
        R"({"type":"prism","id":"room-domain","payloadVersion":1,"space":{"id":"room",
           "anchor":{"surfaceId":"floor","slotX":"0","slotZ":"0"}},"parent":{"id":"exterior",
           "anchor":{"surfaceId":"exterior","slotX":"0","slotZ":"0"}},"instanceId":"","storeyId":"village-storey",
           "footprint":{"frame":{"cellUnitMetres":{"numerator":1,"denominator":1},
           "heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"NegativeZ","datum":"WorldY0"},
           "rects":[{"minX":"3","minZ":"3","maxX":"4","maxZ":"4"}],"rings":[]},"lowerY":0,"upperY":1})"));
    auto& slots = support.get("references").elements();
    slots.push_back(reference("/patches/0/records/0/parent/anchor/surfaceId", {"World", "Surface", "exterior"}));
    slots.push_back(reference("/patches/0/records/0/parent/id", {"World", "Record", "exterior"}));
    slots.push_back(reference("/patches/0/records/1/parent/anchor/surfaceId", {"World", "Surface", "exterior"}));
    slots.push_back(reference("/patches/0/records/1/parent/id", {"World", "Record", "exterior"}));
    slots.push_back(reference("/patches/0/records/1/space/anchor/surfaceId", {"Local", "Surface", "floor"}));
    slots.push_back(reference("/patches/0/records/1/space/id", {"Local", "Record", "room"}));
    slots.push_back(reference("/patches/0/records/1/storeyId", {"World", "Storey", "village-storey"}));
    auto text = support.json();
    auto declaration = resource_named(manifest, "deck-support");
    pin_resource(declaration, {"room-support", "assets/room-support", digest(text)});
    manifest.get("resources").elements().push_back(std::move(declaration));
    files.push_back({"assets/room-support", std::move(text)});
    deck.set("id", row::text("room-deck"));
    deck.set("supportResourceIds", row::read(R"(["room-support"])"));
    manifest.get("assets").elements().push_back(std::move(deck));
}

prefab_variant variant(std::string_view id, void (*change)(row&), bool overlap = false) {
    auto prefab = fixture("tower");
    prefab.set("id", row::text(id));
    change(prefab);
    const auto path = "assets/" + std::string(id);
    auto file = prefab.json();
    const auto resource_digest = digest(file);
    auto manifest = fixture("manifest");
    auto resource = resource_named(manifest, "tower");
    pin_resource(resource, {std::string(id), path, resource_digest});
    manifest.get("resources").elements().push_back(std::move(resource));
    std::vector<asset_file> files{{path, std::move(file)}};
    std::string suppressed_digest;
    if (overlap) {
        auto& assets = manifest.get("assets").elements();
        const auto deck =
            std::ranges::find_if(assets, [](const auto& model) { return model.get("id").text() == "deck"; });
        if (deck == assets.end())
            throw std::logic_error("Asset manifest needs deck");
        auto room_model = *deck;
        auto shadow = *deck;
        shadow.set("id", row::text("shadow-deck"));
        shadow.set("supportResourceIds", row::read(R"(["alias"])"));
        shadow.set("lightResourceIds", row::read("[]"));
        assets.push_back(std::move(shadow));

        auto support = map_prefab_inventory_trace::file("fixtures/map/maps/yard/assets/deck-support");
        constexpr std::string_view before = R"("floor")";
        constexpr std::string_view after = R"("deck-support/floor")";
        for (std::size_t at = 0; (at = support.find(before, at)) != std::string::npos; at += after.size())
            support.replace(at, before.size(), after);
        suppressed_digest = digest(support);
        auto declaration = resource_named(manifest, "deck-support");
        pin_resource(declaration, {"alias", "assets/alias", suppressed_digest});
        manifest.get("resources").elements().push_back(std::move(declaration));
        files.push_back({"assets/alias", std::move(support)});
        add_room_model(manifest, std::move(room_model), files);
    }
    auto manifest_file = manifest.json();
    const auto manifest_digest = digest(manifest_file);
    files.push_back({"assets/manifest", std::move(manifest_file)});
    return {std::string(id), resource_digest, manifest_digest, std::move(files), std::move(suppressed_digest)};
}

prefab_variant beam_variant() {
    auto result = variant("tower-with-world-floor", chain_with_outside_points);
    auto support = fixture("deck-support");
    auto& patch = support.get("patches").elements().front();
    patch.get("records").elements().push_back(row::read(
        R"({"type":"chain","id":"beam","kind":1,"sourcePatch":null,"vertices":[
           {"vertex":{"surfaceId":"cave-floor","address":{"x":"36","z":"20","d":1}},"heightUnits":0},
           {"vertex":{"surfaceId":"cave-floor","address":{"x":"40","z":"20","d":1}},"heightUnits":0}]})"));
    auto& slots = support.get("references").elements();
    slots.push_back(reference("/patches/0/records/0/vertices/0/vertex/surfaceId", {"World", "Surface", "cave-floor"}));
    slots.push_back(reference("/patches/0/records/0/vertices/1/vertex/surfaceId", {"World", "Surface", "cave-floor"}));
    auto text = support.json();

    auto manifest = row::read(result.files.back().text);
    auto declaration = resource_named(manifest, "deck-support");
    pin_resource(declaration, {"beam-support", "assets/beam-support", digest(text)});
    manifest.get("resources").elements().push_back(std::move(declaration));
    auto& assets = manifest.get("assets").elements();
    const auto deck = std::ranges::find_if(assets, [](const auto& model) { return model.get("id").text() == "deck"; });
    if (deck == assets.end())
        throw std::logic_error("Asset manifest needs deck");
    auto beam = *deck;
    beam.set("id", row::text("beam-deck"));
    beam.set("supportResourceIds", row::read(R"(["beam-support"])"));
    assets.push_back(std::move(beam));

    result.files.back().text = manifest.json();
    result.manifest_digest = digest(result.files.back().text);
    result.files.push_back({"assets/beam-support", std::move(text)});
    result.map_floor_beam = true;
    return result;
}

} // namespace

linked_prefabs::linked_prefabs()
    : chain_(variant("tower-with-world-floor", chain_with_outside_points)),
      strip_(variant("tower-with-world-chains", strip_with_outside_chains)),
      overlap_(variant("tower-with-overlapping-names", chain_on_overlapping_names, true)), beam_(beam_variant()) {}

const prefab_variant* linked_prefabs::for_seed(std::uint64_t seed) const {
    if (seed % 10 == 7)
        return &beam_;
    switch ((seed ^ (seed >> 2U)) % 4) {
    case 1:
        return &chain_;
    case 2:
        return &strip_;
    case 3:
        // This model names the outdoor room in its first place.
        return has_far_outdoors(seed) ? nullptr : &overlap_;
    default:
        return nullptr;
    }
}

std::vector<asset_file> renamed_resource_files(const resource_rename& names) {
    auto manifest = fixture("manifest");
    const auto rename = [&](row& list) {
        for (auto& id : list.elements())
            if (id.text() == names.from)
                id = row::text(names.to);
    };
    for (auto& asset : manifest.get("assets").elements()) {
        rename(asset.get("lightResourceIds"));
        rename(asset.get("supportResourceIds"));
    }
    for (auto& resource : manifest.get("resources").elements()) {
        auto& pin = resource.get("reference");
        if (pin.get("id").text() == names.from)
            pin.set("id", row::text(names.to));
        rename(resource.get("dependencies"));
    }
    std::vector<asset_file> files;
    if (names.from == "deck-support") {
        auto hut = map_prefab_inventory_trace::file("fixtures/map/maps/yard/assets/hut");
        const std::string from = "/deck-support/";
        const std::string to = "/" + std::string(names.to) + "/";
        for (std::size_t at = 0; (at = hut.find(from, at)) != std::string::npos; at += to.size())
            hut.replace(at, from.size(), to);
        pin_resource(resource_named(manifest, "hut"), {"hut", "assets/hut", digest(hut)});
        files.push_back({"assets/hut", std::move(hut)});
    }
    files.push_back({"assets/manifest", manifest.json()});
    return files;
}

} // namespace map_random
