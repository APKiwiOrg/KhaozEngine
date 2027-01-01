#include "scene_owners.hpp"

#include "map_text.hpp"
#include "refusal_error.hpp"
#include "scene_generation.hpp"
#include "scene_observer.hpp"

#include <algorithm>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

template <typename Row> std::span<const Row> one(const Row* row) noexcept {
    return row ? std::span(row, 1) : std::span<const Row>{};
}

} // namespace

bool scene_key_less::operator()(scene_dependency_key left, scene_dependency_key right) const noexcept {
    const auto kind = ordinal_compare(left.kind, right.kind);
    return kind == 0 ? ordinal_compare(left.id, right.id) < 0 : kind < 0;
}

effective_authored_rows empty_scene_input() noexcept {
    return {.placements = std::span<const prefab_placement>{},
            .instances = std::span<const prefab_instance>{},
            .attachments = std::span<const prefab_attachment_transfer>{},
            .transforms = std::span<const standalone_transform>{},
            .roofs = std::span<const prefab_reference>{},
            .backing = {},
            .geometry = {std::span<const root_surface>{}, std::span<const effective_authored_patch>{}},
            .transfers = std::span<const prefab_binding_transfer>{},
            .roof_links = std::span<const prefab_roof_link>{},
            .roof_groups = std::span<const prefab_roof_group>{},
            .lights = std::span<const prefab_light>{},
            .markers = std::span<const prefab_marker>{},
            .storeys = std::span<const prefab_storey>{},
            .water_media = std::span<const water_medium>{},
            .water_bodies = std::span<const water_body>{}};
}

effective_authored_rows scene_owner::input() const noexcept {
    auto result = empty_scene_input();
    result.placements = one(placement ? &*placement : nullptr);
    result.instances = one(instance);
    result.attachments = attachments;
    result.transforms = transforms;
    result.roof_links = one(roof_link);
    result.roof_groups = one(roof_group);
    result.lights = one(light);
    result.markers = one(marker);
    result.water_media = media;
    result.water_bodies = one(water);
    return result;
}

std::string_view scene_owners::text(std::string_view value) { return *strings_.emplace(value).first; }

scene_dependency_key scene_owners::key(scene_dependency_key value) { return {text(value.kind), text(value.id)}; }

std::pair<std::string_view, scene_owner&> scene_owners::start(scene_dependency_key name, map_tile_coord storage) {
    std::string owner_id(name.kind);
    owner_id.append(":").append(name.id);
    const auto [found, fresh] = owners.try_emplace(std::move(owner_id));
    if (!fresh)
        reject(refusal(refusal_reason::identity_duplicate)
                   .owner_id(std::string_view(found->first))
                   .tile_x(storage.x)
                   .tile_z(storage.z));
    auto& result = found->second;
    result.storage = storage;
    return {found->first, result};
}

void scene_owners::add_native(scene_dependency_key name, map_tile_coord storage, scene_box bounds,
                              std::string_view digest) {
    const auto owned = key(name);
    auto row = scene_resource{owned, storage, bounds, std::string(digest), {}, {}};
    if (!rows.try_emplace(owned, std::move(row)).second)
        reject(refusal(refusal_reason::identity_duplicate).entity_id(name.id).child_kind(name.kind));
    encounter.push_back(owned);
}

void scene_owners::add_owned(scene_owner& owner, std::string_view id, scene_dependency_key name,
                             std::optional<scene_box> bounds, std::span<const scene_dependency_key> dependencies,
                             std::string digest) {
    const auto owned = key(name);
    if (rows.contains(owned))
        reject(refusal(refusal_reason::identity_duplicate).owner_id(id).entity_id(name.id).child_kind(name.kind));
    auto entry = scene_resource{owned, owner.storage, bounds, std::move(digest), {}, id};
    entry.dependencies.reserve(dependencies.size());
    for (const auto dependency : dependencies)
        entry.dependencies.push_back(key(dependency));
    rows.emplace(owned, std::move(entry));
    encounter.push_back(owned);
    owner.resources.push_back(owned);
}

void scene_owners::complete_edges(const record_places& records, const scene_observer& observer) {
    std::set<std::pair<std::string_view, std::string_view>> seen;
    const auto add_edge = [&](std::string_view from, std::string_view to) {
        if (seen.emplace(from, to).second)
            owners.find(from)->second.owner_edges.push_back(to);
    };
    for (const auto key : encounter) {
        auto& row = rows.find(key)->second;
        const auto origin = row.owner;
        if (!origin)
            continue;
        const auto& source = owners.find(*origin)->second;
        for (const auto dependency : row.dependencies) {
            const auto target = rows.find(dependency);
            if (target == rows.end())
                continue;
            const auto destination = target->second.owner;
            if (!destination)
                continue;
            // Rooms and links bring a group in, so it needs no place, and none that spans the ground between its rooms.
            if (key.kind == "RoofGroup")
                row.bounds.reset();
            if (dependency.kind == "RoofGroup")
                target->second.bounds.reset();
            add_edge(*origin, *destination);
            if (key.kind == "RoofLink" || key.kind == "RoofGroup" || key.kind == "Light" ||
                (key.kind == "Surface" && (source.instance || !source.attachments.empty()))) {
                add_edge(*destination, *origin);
                if (observer.back != nullptr)
                    observer.back(observer.context, {key, dependency});
            }
        }
    }
    const auto native_rooms = [&](const scene_resource& group) {
        std::optional<scene_box> place;
        for (const auto dependency : group.dependencies) {
            const auto record = records.find(dependency.id);
            if (dependency.kind != "Record" || record == records.end())
                continue;
            const auto id = scene_patch_id(record->second);
            if (const auto& patch = rows.find({"Patch", id})->second.bounds; patch)
                place = place ? scene_union(*place, *patch) : *patch;
        }
        return place;
    };
    for (const auto key : encounter) {
        auto& row = rows.find(key)->second;
        if (key.kind == "RoofLink") {
            const auto roof = std::ranges::find(row.dependencies, "Placement", &scene_dependency_key::kind);
            if (const auto placed = roof == row.dependencies.end() ? rows.end() : rows.find(*roof);
                placed != rows.end())
                row.bounds = placed->second.bounds;
        } else if (key.kind == "RoofGroup" && row.bounds) {
            if (const auto place = native_rooms(row); place)
                row.bounds = place;
        }
    }
}

} // namespace khaoz::worlddata::map
