#include "scene_effective_input.hpp"

#include "foliage_json.hpp"
#include "map_text.hpp"

#include <set>

namespace khaoz::worlddata::map {
namespace {

struct scene_input_backing {
    scene_input_backing(std::shared_ptr<const void> owners, scene_native_input acquired)
        : merged(std::move(owners)), native(std::move(acquired)) {}

    std::shared_ptr<const void> merged;
    scene_native_input native;
    std::vector<const root_surface*> descriptors;
    std::vector<std::size_t> ranks;
    std::vector<effective_authored_patch> patches;
    std::vector<standalone_transform> transforms;
};

} // namespace

scene_effective_input make_scene_effective_input(const scene_generation& source, scene_merge_result owners,
                                                 scene_native_input native, std::span<const std::string_view> declared,
                                                 bool compose_native) {
    auto backing = std::make_shared<scene_input_backing>(owners.authored.backing, std::move(native));
    const auto& lease = *backing->native.lease;
    const auto& picture = lease.picture();
    std::set<std::string_view, ordinal_less> seen_surfaces;
    std::set<scene_dependency_key, scene_key_less> seen_poses;
    for (const auto& pose : owners.authored.transforms.value_or(std::span<const standalone_transform>{})) {
        if (seen_poses.insert({pose.kind, pose.owner_id}).second)
            backing->transforms.push_back(pose);
    }
    const auto append_pose = [&](scene_dependency_key key) {
        const auto at = source.native().poses.find(key);
        if (at != source.native().poses.end() && seen_poses.insert(key).second)
            backing->transforms.push_back(*at->second);
    };
    const auto append_surface = [&](const map_surface& surface) {
        if (seen_surfaces.insert(surface.ground.id).second) {
            backing->descriptors.push_back(surface.row);
            backing->ranks.push_back(static_cast<std::size_t>(&surface - picture.surfaces.data()));
            append_pose({"Surface", surface.ground.id});
        }
    };
    backing->descriptors.reserve(backing->native.surfaces.size() + declared.size());
    backing->ranks.reserve(backing->descriptors.capacity());
    for (const auto* surface : backing->native.surfaces)
        append_surface(*surface);
    for (const auto id : declared)
        if (const auto* surface = lease.surface(id))
            append_surface(*surface);
        else
            reject(refusal(refusal_reason::reference_missing).surface_id(id).field_path("Surfaces"));
    backing->patches.reserve(backing->native.patches.size());
    for (const auto& patch : backing->native.patches) {
        backing->patches.push_back({patch.payload.get(), foliage::parse_digest(patch.digest)});
        for (const auto& record : patch.payload->data().records)
            append_pose({"Record", record.id});
    }
    effective_enumeration_options options;
    options.root_digest = owners.root_digest;
    options.authored = std::move(owners.authored);
    options.authored.backing = backing;
    options.authored.geometry.selected_surfaces = backing->descriptors;
    options.authored.geometry.patches = backing->patches;
    options.authored.transforms = backing->transforms;
    if (compose_native) {
        const auto* digest = std::get_if<std::string>(&picture.root->native_digest());
        if (!digest)
            reject(refusal(refusal_reason::prefab_state_unreadable));
        options.native_source = effective_source_identity{*digest, picture.snapshot_id};
    }
    return {std::move(options), backing->ranks, backing->patches.size()};
}

} // namespace khaoz::worlddata::map
