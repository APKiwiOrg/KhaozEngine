#include "scene_reach.hpp"

#include "refusal_error.hpp"
#include "scene_generation.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <utility>

namespace khaoz::worlddata::map {

std::optional<space_pose> scene_pose(const scene_native_ground& ground, std::string_view kind, std::string_view id) {
    const auto at = ground.rows->poses.find({kind, id});
    if (at == ground.rows->poses.end())
        return std::nullopt;
    const auto& row = at->second->pose;
    return space_pose{row.x, row.y, row.z, row.yaw_radians, row.scale};
}

effective_surface scene_surface(const scene_native_ground& ground, const map_lease& lease, std::string_view id) {
    const auto* found = lease.surface(id);
    if (!found)
        reject(refusal(refusal_reason::reference_missing).surface_id(id).field_path("Surface"));
    return {found->ground, {}, scene_pose(ground, "Surface", id)};
}

scene_reach::scene_reach(const scene_native_ground& ground, const map_lease& lease,
                         stored_records::patch_lookup patches, scene_acquisition_admission::workspace* workspace)
    : ground_(&ground), lease_(&lease), workspace_(workspace), patches_(patches),
      stored_(std::move(patches), [this](std::uint64_t bytes) { reserve(bytes); }),
      places_{[this](std::string_view id) -> const effective_surface& { return surface(id); },
              [this](const record_ref& reference) { return stored_.find(reference); },
              [this](std::string_view id) { return scene_pose(*ground_, "Record", id); },
              [this](patch_key_view key) { return patches_(key) != nullptr; }} {}

scene_reach::~scene_reach() {
    if (workspace_)
        workspace_->release(reserved_);
}

void scene_reach::reserve(std::uint64_t bytes) {
    if (workspace_)
        workspace_->reserve(bytes);
    reserved_ += bytes;
}

const effective_surface& scene_reach::surface(std::string_view id) {
    if (stands_.ground.id != id)
        stands_ = scene_surface(*ground_, *lease_, id);
    return stands_;
}

bool scene_reach::touches(const membership_rect& extent) const {
    return std::ranges::any_of(ground_->windows, [&](const auto& window) { return window.touches(extent); });
}

bool scene_reach::counts(const surface_patch_view& patch) {
    const fp::FpScope scope;
    const auto known = [&](const open_record& row) {
        return std::ranges::any_of(row.elsewhere, [&](const far_patch& at) {
            return places_.read({at.surface->ground.id, at.slot_x, at.slot_z});
        });
    };
    std::vector<const topology_record*> records;
    auto at = open_.find(patch.key);
    if (at == open_.end()) {
        const auto& stands = surface(patch.key.surface_id);
        if (ground_->placed && touches(patch_extent(scope, stands.ground.frame, stands.pose, patch)))
            return true;
        for (const auto& record : patch.records)
            if (!covers_cells_of(patch.key, record))
                records.push_back(&record);
        at = open_.try_emplace(patch.key).first;
    } else {
        for (const auto& row : at->second)
            if (known(row))
                records.push_back(row.record);
        std::erase_if(at->second, known);
    }
    std::vector<far_patch> elsewhere;
    for (const auto* record : records) {
        if (record_lies_over(scope, *record, places_, [&](const auto& extent) { return touches(extent); }))
            return true;
        elsewhere.clear();
        visit_elsewhere(*record, places_, [&](patch_key_view key) {
            elsewhere.push_back({lease_->surface(key.surface_id), key.slot_x, key.slot_z});
            if (touches(slots_around(scope, key, places_)) && near_.insert(key).second)
                reserve(64);
        });
        if (!elsewhere.empty()) {
            // A full list of rows grows to twice its size. The copy of the patches has no room to spare.
            reserve(2 * sizeof(open_record) + sizeof(far_patch) * elsewhere.size());
            at->second.push_back({record, elsewhere});
        }
    }
    return false;
}

std::optional<patch_key_view> scene_reach::next_near() {
    while (!near_.empty()) {
        const auto key = near_.extract(near_.begin()).value();
        if (!places_.read(key))
            return key;
    }
    return std::nullopt;
}

} // namespace khaoz::worlddata::map
