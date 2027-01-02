#include "scene_effective_input.hpp"

#include "foliage_json.hpp"
#include "map_text.hpp"

#include <set>

namespace khaoz::worlddata::map {
namespace {

struct scene_geometry_backing {
    std::shared_ptr<const scene_source> source;
    std::vector<scene_native_patch> payloads;
    std::vector<effective_authored_patch> patches;
};

struct scene_input_backing {
    std::shared_ptr<const void> merged;
    std::shared_ptr<scene_geometry_backing> geometry;
    std::vector<const root_surface*> descriptors;
    std::vector<const map_surface*> floors;
    std::vector<standalone_transform> transforms;
    std::vector<prefab_storey> storeys;
};

/// These storeys and those that the records name, each once.
std::vector<prefab_storey> storeys_of(const scene_source& source, std::span<const prefab_storey> known,
                                      std::span<const effective_authored_patch> patches) {
    std::vector<prefab_storey> storeys(known.begin(), known.end());
    std::set<std::string_view, ordinal_less> names;
    for (const auto& patch : patches)
        for (const auto& record : patch.patch->data().records)
            if (const auto* prism = std::get_if<prism_domain>(&record.value); prism && prism->storey_id)
                names.insert(*prism->storey_id);
    for (const auto name : names)
        if (const auto* storey = name.empty() || std::ranges::find(known, name, &prefab_storey::id) != known.end()
                                     ? nullptr
                                     : source.storey(name))
            storeys.push_back(*storey);
    return storeys;
}

} // namespace

scene_effective_input make_scene_effective_input(const std::shared_ptr<const scene_source>& source,
                                                 scene_merge_result owners, scene_native_input native,
                                                 std::span<const std::string_view> declared, bool compose_native) {
    auto backing = std::make_shared<scene_input_backing>();
    backing->merged = owners.authored.backing;
    backing->geometry = std::make_shared<scene_geometry_backing>();
    backing->geometry->source = source;
    backing->geometry->payloads = std::move(native.patches);
    std::set<std::string_view, ordinal_less> seen_surfaces;
    std::set<scene_dependency_key, scene_key_less> seen_poses;
    for (const auto& pose : owners.authored.transforms.value_or(std::span<const standalone_transform>{})) {
        if (seen_poses.insert({pose.kind, pose.owner_id}).second)
            backing->transforms.push_back(pose);
    }
    const auto append_pose = [&](scene_dependency_key key) {
        if (const auto* pose = source->pose(key); pose && seen_poses.insert(key).second)
            backing->transforms.push_back(*pose);
    };
    const auto append_surface = [&](const map_surface& surface) {
        if (seen_surfaces.insert(surface.ground.id).second) {
            backing->descriptors.push_back(surface.row);
            backing->floors.push_back(&surface);
            append_pose({"Surface", surface.ground.id});
        }
    };
    backing->descriptors.reserve(native.surfaces.size() + declared.size());
    backing->floors.reserve(backing->descriptors.capacity());
    for (const auto* surface : native.surfaces)
        append_surface(*surface);
    for (const auto id : declared)
        if (const auto* surface = native.ground->surface(id))
            append_surface(*surface);
        else
            reject(refusal(refusal_reason::reference_missing).surface_id(id).field_path("Surfaces"));
    backing->geometry->patches.reserve(backing->geometry->payloads.size());
    for (const auto& patch : backing->geometry->payloads) {
        const auto* held = patch.held ? &*patch.held : nullptr;
        backing->geometry->patches.push_back({patch.payload.get(), foliage::parse_digest(patch.digest), held});
        for (const auto& record : patch.payload->data().records)
            if (!patch.alone || record_counts(held, record.id))
                append_pose({"Record", record.id});
    }
    effective_enumeration_options options;
    options.root_digest = owners.root_digest;
    options.authored = std::move(owners.authored);
    options.authored.backing = backing;
    options.authored.geometry.backing = backing->geometry;
    options.authored.geometry.selected_surfaces = backing->descriptors;
    options.authored.geometry.patches = backing->geometry->patches;
    options.authored.transforms = backing->transforms;
    if (!source->storeys()) {
        backing->storeys =
            storeys_of(*source, effective_rows_or_empty(options.authored.storeys), backing->geometry->patches);
        options.authored.storeys = backing->storeys;
    }
    if (compose_native) {
        const auto digest = native.ground->root_sha256();
        if (digest.empty())
            reject(refusal(refusal_reason::prefab_state_unreadable));
        options.native_source = effective_source_identity{digest, native.ground->snapshot_id()};
    }
    native_ground floors;
    if (compose_native)
        floors = {std::move(native.ground), backing->floors};
    return {std::move(options), std::move(floors), backing->geometry->patches.size()};
}

} // namespace khaoz::worlddata::map
