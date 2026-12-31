#include "scene_merge.hpp"

#include "building_intent.hpp"
#include "refusal_error.hpp"

#include <set>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

struct scene_selection_rows {
    explicit scene_selection_rows(std::shared_ptr<const scene_generation> captured) : source(std::move(captured)) {}

    std::shared_ptr<const scene_generation> source;
    std::vector<prefab_placement> placements;
    std::vector<const prefab_instance*> instances;
    std::vector<prefab_attachment_transfer> attachments;
    std::vector<prefab_binding_transfer> transfers;
    std::vector<standalone_transform> transforms;
    std::vector<prefab_reference> roofs;
    std::vector<prefab_roof_link> roof_links;
    std::vector<prefab_roof_group> roof_groups;
    std::vector<prefab_light> lights;
    std::vector<prefab_marker> markers;
    std::vector<water_medium> water_media;
    std::vector<water_body> water_bodies;
};

template <typename Row> void append(std::vector<Row>& out, const std::optional<std::span<const Row>>& rows) {
    if (rows)
        out.insert(out.end(), rows->begin(), rows->end());
}

scene_merge_result merge(std::shared_ptr<const scene_generation> source, std::span<const std::string_view> owner_ids) {
    if (!source)
        reject(refusal(reason::prefab_state_unreadable));
    auto owned = std::make_shared<scene_selection_rows>(std::move(source));
    auto& generation = *owned->source;
    std::set<scene_dependency_key, scene_key_less> resources;
    std::set<scene_dependency_key, scene_key_less> poses;
    std::set<std::string_view, ordinal_less> medium_keys;
    std::set<std::string_view, ordinal_less> selected(owner_ids.begin(), owner_ids.end());
    const water_body* first_water = nullptr;
    for (const auto id : selected) {
        const auto found = generation.contents().owners.find(id);
        if (found == generation.contents().owners.end())
            reject(refusal(reason::reference_missing).owner_id(id));
        const auto& owner = found->second;
        const auto input = owner.input();
        resources.insert(owner.resources.begin(), owner.resources.end());
        append(owned->placements, input.placements);
        if (owner.instance)
            owned->instances.push_back(owner.instance);
        append(owned->attachments, input.attachments);
        append(owned->transfers, input.transfers);
        append(owned->roof_links, input.roof_links);
        append(owned->roof_groups, input.roof_groups);
        append(owned->lights, input.lights);
        append(owned->markers, input.markers);
        append(owned->water_bodies, input.water_bodies);
        for (const auto& pose : effective_rows_or_empty(input.transforms))
            if (poses.insert({pose.kind, pose.owner_id}).second)
                owned->transforms.push_back(pose);
        if (owner.water && !first_water) {
            first_water = owner.water;
            for (const auto& medium : effective_rows_or_empty(input.water_media))
                if (medium_keys.insert(medium.key).second)
                    owned->water_media.push_back(medium);
        }
    }
    const auto& root = *generation.lease().picture().root;
    auto input = empty_scene_input();
    if (const auto* block = root.building_intent()) {
        std::vector<const prefab_reference*> selected_roofs;
        for (const auto resource : resources) {
            const auto found = generation.contents().roof_annotations.find(resource);
            if (found != generation.contents().roof_annotations.end())
                selected_roofs.insert(selected_roofs.end(), found->second.begin(), found->second.end());
        }
        std::ranges::sort(selected_roofs);
        for (const auto* roof : selected_roofs)
            owned->roofs.push_back(*roof);
        input.storeys = std::span(block->data().storeys);
    }
    input.placements = owned->placements;
    input.instances.emplace(std::span<const prefab_instance* const>(owned->instances));
    input.attachments = owned->attachments;
    input.transfers = owned->transfers;
    input.transforms = owned->transforms;
    input.roofs = owned->roofs;
    input.roof_links = owned->roof_links;
    input.roof_groups = owned->roof_groups;
    input.lights = owned->lights;
    input.markers = owned->markers;
    input.water_media = owned->water_media;
    input.water_bodies = owned->water_bodies;
    input.map_roofs = &generation.contents().roofs;
    input.backing = owned;
    return {input, generation.root_digest()};
}

} // namespace

std::variant<scene_merge_result, refusal> merge_scene_owners(std::shared_ptr<const scene_generation> source,
                                                             std::span<const std::string_view> owner_ids) noexcept {
    try {
        return merge(std::move(source), owner_ids);
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
