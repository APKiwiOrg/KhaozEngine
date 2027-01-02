#pragma once

#include "map_loose_pieces.hpp"
#include "map_painted_ground.hpp"
#include "map_random_rows.hpp"

#include <algorithm>
#include <cstddef>
#include <map>
#include <memory>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

/// Where a made-up building or object stands.
struct model_seat {
    std::string id;
    double x = 0;
    double z = 0;
    double yaw = 0;
};

/// The buildings and the objects of a made-up map.
struct model_seats {
    std::vector<model_seat> houses{};
    std::vector<model_seat> stands{};
};

/// A building and an object that bring nothing but one cell of paint, a metre wide, for one floor of the map.
class painting_models {
  public:
    explicit painting_models(const std::string& floor) {
        using map_random::row;
        const auto patch = [](std::string_view name) {
            return row::read(level_text(patch_key(name, 0, 0), {.width = 1, .depth = 1}, std::byte{3}, ""));
        };
        const auto paints = [&](std::string_view path) {
            return row::read(R"({"path":")" + std::string(path) +
                             R"(","target":{"scope":"World","kind":"Surface","id":")" + floor + "\"}}");
        };

        auto house = asset("hut");
        house.set("id", row::text("painting-house"));
        house.set("roofs", row::read("[]"));
        auto& children = house.get("children").elements();
        std::erase_if(children, [](const row& child) { return child.get("key").get("key").text() != "paint"; });
        auto& child = children.front();
        child.get("surface").set("paintTargetSurfaceId", row::text(floor));
        child.get("patches").elements() = {patch("paint")};
        child.get("references").elements().back() = paints("/surface/paintTargetSurfaceId");

        auto stand = asset("deck-support");
        auto& surface = stand.get("surfaces").elements().front();
        surface.set("role", row::text("PaintOverride"));
        surface.set("paintTargetSurfaceId", row::text(floor));
        stand.get("patches").elements() = {patch("floor")};
        stand.get("references").elements().push_back(paints("/surfaces/0/paintTargetSurfaceId"));

        auto manifest = asset("manifest");
        const auto house_text = house.json(), stand_text = stand.json();
        house_hash_ = hash_of(house_text);
        declare(manifest, {"hut", "painting-house", house_hash_});
        declare(manifest, {"deck-support", "painting-support", hash_of(stand_text)});
        auto& assets = manifest.get("assets").elements();
        auto model = *std::ranges::find_if(assets, [](const row& one) { return one.get("id").text() == "deck"; });
        model.set("id", row::text("painting-stand"));
        model.set("supportResourceIds", row::read(R"(["painting-support"])"));
        model.set("lightResourceIds", row::read("[]"));
        assets.push_back(std::move(model));
        const auto text = manifest.json();
        manifest_hash_ = hash_of(text);
        models_ = yard_models_with({{"assets/manifest", text},
                                    {"assets/painting-house", house_text},
                                    {"assets/painting-support", stand_text}});
    }

    [[nodiscard]] const std::shared_ptr<const verified_assets>& models() const noexcept { return models_; }

    /// A map of made-up floors that names no model so far, with these buildings and objects.
    [[nodiscard]] std::string with(std::string map, const model_seats& seats) const {
        map = changed(map, {value_of(map, "nativeAssets"), R"([{"id":"manifest","path":"assets/manifest","sha256":")" +
                                                               manifest_hash_ + R"(","payloadVersion":1}])"});
        std::string instances, placements;
        for (const auto& seat : seats.houses)
            instances.append(instances.empty() ? "" : ",")
                .append(R"({"id":")" + seat.id + R"(","resourceId":"painting-house","resourceSha256":")" + house_hash_ +
                        R"(","transform":{"position":{"x":)" + json_number(seat.x) + R"(,"y":0,"z":)" +
                        json_number(seat.z) + R"(},"yawRadians":)" + json_number(seat.yaw) +
                        R"(,"scale":1},"bindings":{"entries":[{"child":{"kind":"Surface","key":"paint"},"worldId":")" +
                        seat.id + R"(/paint","numericId":null,"removed":false}]},"overrides":[]})");
        for (const auto& seat : seats.stands)
            placements.append(placements.empty() ? "" : ",")
                .append(R"({"id":")" + seat.id + R"(","kind":"deck","x":)" + json_number(seat.x) + R"(,"y":0,"z":)" +
                        json_number(seat.z) + R"(,"yaw":)" + json_number(seat.yaw) +
                        R"(,"scale":1,"tags":[],"assetId":"painting-stand"})");
        if (!placements.empty())
            map = with_rows(std::move(map), {"placements", placements});
        const std::string next = map.find(R"("nativeResourceTransforms":[)") == std::string::npos
                                     ? R"("supportRecipe":)"
                                     : R"("nativeResourceTransforms":[)";
        return changed(std::move(map), {next, R"("prefabs":{"payloadVersion":1,"expansionVersion":1,"instances":[)" +
                                                  instances + R"(],"transfers":[],"attachments":[]},)" + next});
    }

  private:
    struct new_resource {
        std::string_view like;
        std::string id;
        std::string hash;
    };

    static map_random::row asset(std::string_view name) {
        return map_random::row::read(read_bytes("fixtures/map/maps/yard/assets/" + std::string(name)));
    }
    static void declare(map_random::row& manifest, const new_resource& added) {
        using map_random::row;
        auto& resources = manifest.get("resources").elements();
        auto resource = *std::ranges::find_if(
            resources, [&](const row& one) { return one.get("reference").get("id").text() == added.like; });
        auto& reference = resource.get("reference");
        reference.set("id", row::text(added.id));
        reference.set("path", row::text("assets/" + added.id));
        reference.set("sha256", row::text(added.hash));
        resource.set("dependencies", row::read("[]"));
        resources.push_back(std::move(resource));
    }

    std::string house_hash_;
    std::string manifest_hash_;
    std::shared_ptr<const verified_assets> models_;
};

} // namespace khaoz::worlddata::map::test_folder
