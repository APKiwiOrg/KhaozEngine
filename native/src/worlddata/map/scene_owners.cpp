#include "scene_owners.hpp"

#include "map_text.hpp"
#include "refusal_error.hpp"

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

scene_box scene_union(scene_box left, scene_box right) noexcept {
    return {std::min(left.min_x, right.min_x), std::min(left.min_y, right.min_y), std::min(left.min_z, right.min_z),
            std::max(left.max_x, right.max_x), std::max(left.max_y, right.max_y), std::max(left.max_z, right.max_z)};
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

std::pair<std::string_view, scene_owner&> scene_owners::start(scene_dependency_key identity, map_tile_coord storage) {
    std::string owner_id(identity.kind);
    owner_id.append(":").append(identity.id);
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

void scene_owners::add_owned(scene_owner& owner, std::string_view id, scene_dependency_key name, scene_box bounds,
                             std::span<const scene_dependency_key> dependencies, std::string digest) {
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

void scene_owners::complete_edges() {
    std::set<std::pair<std::string_view, std::string_view>> seen;
    const auto add_edge = [&](std::string_view from, std::string_view to) {
        if (seen.emplace(from, to).second)
            owners.find(from)->second.owner_edges.push_back(to);
    };
    for (const auto key : encounter) {
        const auto& row = rows.find(key)->second;
        const auto from = row.owner.value_or("");
        if (from.empty())
            continue;
        const auto& source = owners.find(from)->second;
        for (const auto dependency : row.dependencies) {
            const auto target = rows.find(dependency);
            if (target == rows.end())
                continue;
            const auto to = target->second.owner.value_or("");
            if (to.empty())
                continue;
            add_edge(from, to);
            if (key.kind == "RoofLink" || key.kind == "RoofGroup" || key.kind == "Light" ||
                (key.kind == "Surface" && (source.instance || !source.attachments.empty())))
                add_edge(to, from);
        }
    }
    for (const auto key : encounter) {
        if (key.kind != "RoofLink" && key.kind != "RoofGroup" && key.kind != "Storey")
            continue;
        auto& row = rows.find(key)->second;
        std::optional<scene_box> bounds;
        for (const auto dependency : row.dependencies)
            if (const auto found = rows.find(dependency); found != rows.end())
                bounds = bounds ? scene_union(*bounds, found->second.bounds) : found->second.bounds;
        if (bounds)
            row.bounds = *bounds;
    }
}

} // namespace khaoz::worlddata::map
