#include "composed_source.hpp"

#include "lattice_answer.hpp"
#include "paint_window_search.hpp"

#include "answer_errors.hpp"
#include "normal_form.hpp"
#include "refusal_error.hpp"
#include "resource_pose.hpp"
#include "root_surfaces.hpp"
#include "surface_scope.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <bit>
#include <map>
#include <ranges>
#include <set>
#include <tuple>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

template <typename T, typename Work> lattice_result<T> guarded_compose(Work work) noexcept {
    try {
        return work();
    } catch (const not_exact& error) {
        return error.status;
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const limit_reached& error) {
        return error.detail;
    } catch (...) {
        return refusal(reason::out_of_memory);
    }
}

using pose_key = std::optional<std::tuple<double, double, double, double, double>>;

pose_key key_of(const std::optional<space_pose>& pose) noexcept {
    return pose ? pose_key(std::tuple{pose->x, pose->y, pose->z, pose->yaw_radians, pose->scale}) : std::nullopt;
}

struct native_group {
    std::optional<space_pose> pose;
    std::vector<const map_surface*> floors;
};

struct native_owner {
    std::size_t group;
    std::optional<space_pose> pose;
};

std::string identity(std::string_view context, acquisition_identity native) {
    const fp::FpScope scope;
    std::string buffer;
    auto hash = digest_stream("");
    form_writer writer(scope, buffer, member_order::written, hash);
    writer.array([&] {
        writer.text(context);
        writer.text(native.snapshot);
        writer.text(native.root);
    });
    writer.flush();
    return std::string("composed:") + hex_text(hash.digest());
}

} // namespace

struct composed_source_data {
    composed_source_data(std::shared_ptr<const stored_ground> native, effective_source geometry)
        : ground(std::move(native)), generated(std::move(geometry)),
          snapshot(identity(generated.root_sha256(), {ground->snapshot_id(), ground->root_sha256()})) {}

    std::shared_ptr<const stored_ground> ground;
    effective_source generated;
    std::string snapshot;
    std::vector<native_group> groups;
    std::map<std::string_view, native_owner, ordinal_less> owners;
    bool whole = false;
};

namespace {

class composed_session final : public acquisition_source {
  public:
    composed_session(std::shared_ptr<const composed_source_data> data, const space_scope& scope,
                     const effective_session_options& options, std::string digest)
        : data_(std::move(data)), limits_(scope.limits),
          budget_(options.shared_budget ? options.shared_budget
                                        : std::make_shared<surface_page_budget>(limits_.page_reads)),
          scope_digest_(std::move(digest)),
          paint_{paint_world_, data_.get(),
                 [](const void* context, std::string_view id) noexcept -> std::optional<space_pose> {
                     const auto& owners = static_cast<const composed_source_data*>(context)->owners;
                     const auto at = owners.find(id);
                     return at == owners.end() ? std::nullopt : at->second.pose;
                 }} {
        require(scope_rectangle(scope, paint_world_));
        const std::set<std::string_view, ordinal_less> selected =
            options.discovery_surfaces ? std::set<std::string_view, ordinal_less>(options.discovery_surfaces->begin(),
                                                                                  options.discovery_surfaces->end())
                                       : std::set<std::string_view, ordinal_less>();
        native_.reserve(data_->groups.size());
        for (const auto& group : data_->groups) {
            const auto local = group.pose ? lattice_value(composed_local_scope(scope, *group.pose)) : scope;
            std::vector<const map_surface*> floors;
            for (const auto* floor : group.floors)
                if (!options.discovery_surfaces || selected.contains(floor->ground.id))
                    floors.push_back(floor);
            const auto& ground = *data_->ground;
            auto result = ground.open(local, {.floors = floors,
                                              .charge_skipped = data_->whole,
                                              .shared_budget = budget_,
                                              .scene_admission = options.scene_admission,
                                              .payloads = options.payloads,
                                              .paint = &paint_});
            if (const auto* error = std::get_if<refusal>(&result))
                reject(*error);
            auto part = std::move(*std::get_if<std::unique_ptr<acquisition_source>>(&result));
            if (part->snapshot_id() != ground.snapshot_id())
                reject(refusal(reason::acquisition_contract_mismatch)
                           .field_path("SnapshotId")
                           .expected_snapshot(ground.snapshot_id())
                           .actual_snapshot(part->snapshot_id()));
            if (part->root_sha256() != ground.root_sha256())
                reject(refusal(reason::acquisition_contract_mismatch)
                           .field_path("RootSha256")
                           .expected_hash(ground.root_sha256())
                           .actual_hash(part->root_sha256()));
            native_.push_back(std::move(part));
        }
        if (data_->generated.has_surfaces())
            generated_ = lattice_value(
                data_->generated.open(scope, {options.discovery_surfaces, budget_, options.scene_admission}));
    }

    std::string_view snapshot_id() const noexcept override { return data_->snapshot; }
    std::string_view root_sha256() const noexcept override { return data_->generated.root_sha256(); }
    const acquisition_reservations& reserved() const noexcept override { return reserved_; }
    std::int32_t pages_read() const noexcept override { return pages_; }
    bool vouches_for_patch_digests() const noexcept override { return true; }

    acquisition_observation<acquisition_discovery> find() noexcept override;
    acquisition_observation<patch_answer> read(patch_key_view key) noexcept override;
    lattice_result<std::optional<effective_surface>> surface(std::string_view id) noexcept override;
    lattice_result<std::optional<std::span<const surface_incident_record>>>
    incidents(patch_key_view key) noexcept override;
    lattice_result<std::span<const surface_incident_record>> over(const membership_rect& window) noexcept override;
    lattice_result<std::span<const record_ref>> stored_over(const membership_rect& window) noexcept override;
    lattice_result<bool> meets(const surface_patch& patch) noexcept override;

  private:
    void reserve(patch_key_view key);
    void merge(found_patches& target, found_patches found, const acquisition_reservations& keys,
               std::optional<std::size_t> group);

    std::shared_ptr<const composed_source_data> data_;
    space_query_limits limits_;
    std::shared_ptr<surface_page_budget> budget_;
    std::string scope_digest_;
    membership_rect paint_world_{};
    /// Where the floors of the window stand in the world, for a search that looks for paint by the painted floor.
    paint_window_search paint_;
    std::vector<std::unique_ptr<acquisition_source>> native_;
    std::unique_ptr<acquisition_source> generated_;
    acquisition_reservations reserved_;
    std::vector<record_ref> stored_over_;
    std::int32_t pages_ = 0;
};

void composed_session::reserve(patch_key_view key) {
    if (reserved_.contains(key))
        return;
    if (reserved_.size() >= static_cast<std::size_t>(limits_.candidate_patches))
        throw limit_reached{refusal(reason::work_capacity_exceeded)
                                .budget("MaxCandidatePatches")
                                .actual_count(static_cast<std::int64_t>(reserved_.size()) + 1)
                                .limit(limits_.candidate_patches)};
    reserved_.insert({std::string(key.surface_id), key.slot_x, key.slot_z});
}

void composed_session::merge(found_patches& target, found_patches found, const acquisition_reservations& keys,
                             std::optional<std::size_t> group) {
    if (found.status == find_status::capacity_exceeded)
        throw limit_reached{found.capacity.value_or(refusal(reason::work_capacity_exceeded))};
    if (found.status != find_status::complete)
        target.status = find_status::incomplete;
    const auto owned = [&](std::string_view id) {
        const auto owner = data_->owners.find(id);
        return group ? (owner != data_->owners.end() && owner->second.group == *group) : owner == data_->owners.end();
    };
    for (const auto& key : keys)
        if (owned(key.surface_id))
            reserve(key.view());
    for (auto& row : found.patches)
        if (owned(row.key.surface_id))
            target.patches.push_back(std::move(row));
    for (auto& range : found.known_empty)
        if (owned(range.surface_id))
            target.known_empty.push_back(std::move(range));
    for (auto& row : found.unavailable)
        if (owned(row.key.surface_id))
            target.unavailable.push_back(std::move(row));
}

acquisition_observation<acquisition_discovery> composed_session::find() noexcept {
    const auto before = pages_;
    auto result = guarded_compose<acquisition_discovery>([&] {
        found_patches found;
        try {
            for (std::size_t index = 0; index < native_.size(); ++index) {
                auto& part = *native_[index];
                const auto prior = part.pages_read();
                auto value = part.find();
                pages_ += part.pages_read() - prior;
                merge(found, lattice_value(std::move(value.value)).found, part.reserved(), index);
            }
            if (generated_) {
                auto value = generated_->find();
                merge(found, lattice_value(std::move(value.value)).found, generated_->reserved(), std::nullopt);
            }
        } catch (limit_reached& error) {
            found = {};
            found.status = find_status::capacity_exceeded;
            found.capacity = std::move(error.detail);
        }
        return acquisition_discovery{std::move(found), snapshot_id(), scope_digest_};
    });
    return {std::move(result), pages_ - before};
}

acquisition_observation<patch_answer> composed_session::read(patch_key_view key) noexcept {
    const auto before = pages_;
    auto result = guarded_compose<patch_answer>([&] {
        reserve(key);
        if (const auto at = data_->owners.find(key.surface_id); at != data_->owners.end()) {
            auto& part = *native_[at->second.group];
            const auto prior = part.pages_read();
            auto value = part.read(key);
            pages_ += part.pages_read() - prior;
            return lattice_value(std::move(value.value));
        }
        if (generated_ && data_->generated.owns_surface(key.surface_id))
            return lattice_value(generated_->read(key).value);
        reject(refusal(reason::reference_missing).surface_id(key.surface_id).patch(key).field_path("SurfaceId"));
    });
    return {std::move(result), pages_ - before};
}

lattice_result<std::optional<effective_surface>> composed_session::surface(std::string_view id) noexcept {
    if (const auto at = data_->owners.find(id); at != data_->owners.end()) {
        auto answer = native_[at->second.group]->surface(id);
        if (auto* row = std::get_if<std::optional<effective_surface>>(&answer); row && *row)
            (*row)->pose = at->second.pose;
        return answer;
    }
    if (generated_)
        return generated_->surface(id);
    return std::optional<effective_surface>{};
}

lattice_result<std::optional<std::span<const surface_incident_record>>>
composed_session::incidents(patch_key_view key) noexcept {
    if (const auto at = data_->owners.find(key.surface_id); at != data_->owners.end())
        return native_[at->second.group]->incidents(key);
    if (generated_)
        return generated_->incidents(key);
    return std::optional<std::span<const surface_incident_record>>{};
}

lattice_result<std::span<const surface_incident_record>>
composed_session::over(const membership_rect& window) noexcept {
    return generated_ ? generated_->over(window) : std::span<const surface_incident_record>{};
}

// The window is the one of the world, and the session of each place has metres of its own. So the ground itself
// answers.
lattice_result<std::span<const record_ref>> composed_session::stored_over(const membership_rect& window) noexcept {
    return guarded_compose<std::span<const record_ref>>([&] {
        stored_over_ = lattice_value(data_->ground->over(window));
        return std::span<const record_ref>(stored_over_);
    });
}

lattice_result<bool> composed_session::meets(const surface_patch& patch) noexcept {
    if (const auto at = data_->owners.find(patch.data().key.surface_id); at != data_->owners.end())
        return native_[at->second.group]->meets(patch);
    return generated_ ? generated_->meets(patch) : false;
}

} // namespace

lattice_result<composed_source> composed_source::build(native_ground native, effective_source_input input,
                                                       std::shared_ptr<const void> owner) noexcept {
    return guarded_compose<composed_source>([&] {
        std::vector<std::string_view> ids;
        ids.reserve(native.floors.size());
        for (const auto* floor : native.floors)
            ids.push_back(floor->ground.id);
        auto geometry = lattice_value(effective_source::build(input, std::move(owner), ids));
        auto data = std::make_shared<composed_source_data>(std::move(native.ground), std::move(geometry));
        data->whole = native.whole;
        std::map<std::string_view, std::optional<space_pose>, ordinal_less> poses;
        for (const auto& surface : input.surfaces)
            poses.emplace(surface.ground.id, surface.pose);
        std::map<pose_key, std::size_t> groups;
        for (const auto* floor : native.floors) {
            const auto id = floor->ground.id;
            const auto order = poses.find(id);
            const auto pose = order == poses.end() ? std::nullopt : order->second;
            if (pose) {
                const auto& p = *pose;
                const fp::FpScope scope;
                (void)lattice_value(valid_pose(scope, {p.x, p.y, p.z, p.yaw_radians, p.scale}));
            }
            const auto [at, fresh] = groups.try_emplace(key_of(pose), data->groups.size());
            if (fresh)
                data->groups.push_back({pose, {}});
            data->groups[at->second].floors.push_back(floor);
            data->owners.emplace(id, native_owner{at->second, pose});
        }
        for (auto& group : data->groups)
            std::ranges::sort(group.floors, ordinal_less{}, [](const map_surface* floor) { return floor->ground.id; });
        return composed_source(std::move(data));
    });
}

effective_session_result composed_source::open(const space_scope& scope,
                                               const effective_session_options& options) const noexcept {
    return guarded_compose<std::unique_ptr<acquisition_source>>([&]() -> std::unique_ptr<acquisition_source> {
        if (const auto error = check_scope(scope))
            reject(*error);
        auto digest = scope_digest(scope);
        if (const auto* error = std::get_if<refusal>(&digest))
            reject(*error);
        return std::make_unique<composed_session>(data_, scope, options, std::move(*std::get_if<std::string>(&digest)));
    });
}

std::string_view composed_source::snapshot_id() const noexcept { return data_->snapshot; }
std::string_view composed_source::root_sha256() const noexcept { return data_->generated.root_sha256(); }
std::span<const effective_record_pose> composed_source::record_poses() const noexcept {
    return data_->generated.record_poses();
}

std::span<const space_storey> composed_source::storeys() const noexcept { return data_->generated.storeys(); }
effective_patch_rows composed_source::patches() const noexcept { return data_->generated.patches(); }

} // namespace khaoz::worlddata::map
