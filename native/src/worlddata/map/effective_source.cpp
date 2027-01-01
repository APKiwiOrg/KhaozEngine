#include "effective_source.hpp"

#include "paint_window_search.hpp"

#include "answer_errors.hpp"
#include "effective_record_index.hpp"
#include "refusal_error.hpp"
#include "scene_acquisition_admission.hpp"
#include "stored_records.hpp"
#include "surface_scope.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <map>
#include <set>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
using surface_lookup = std::map<std::string_view, const effective_surface*, ordinal_less>;

template <typename T, typename Read> lattice_result<T> guarded_effective(const Read& read) noexcept {
    try {
        return read();
    } catch (const limit_reached& error) {
        return error.detail;
    } catch (const not_exact& error) {
        return error.status;
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (...) {
        return refusal(reason::out_of_memory);
    }
}

struct effective_bound_patch {
    const effective_patch_input* input;
    membership_rect bounds;
    const effective_surface* surface;
    const effective_surface* paint_target;
};
static_assert(sizeof(effective_bound_patch) <= 96);

[[noreturn]] void generated_limit() { throw limit_reached{refusal(reason::work_capacity_exceeded)}; }

} // namespace

struct effective_source_data {
    effective_source_data(effective_source_input source, std::shared_ptr<const void> keep)
        : owner(std::move(keep)), input(source), snapshot(std::string("effective:") + std::string(input.digest)),
          index(std::vector<effective_record_extent>{}) {}

    std::shared_ptr<const void> owner;
    effective_source_input input;
    std::string snapshot;
    surface_lookup surfaces;
    std::vector<effective_bound_patch> patches;
    effective_record_index index;

    const effective_bound_patch* patch(patch_key_view key) const noexcept {
        const auto found = std::ranges::lower_bound(patches, key, surface_detail::key_less{},
                                                    [](const auto& row) { return row.input->patch->data().key; });
        return found != patches.end() && found->input->patch->data().key == key ? &*found : nullptr;
    }

    const effective_patch_input* context_patch(patch_key_view key) const noexcept {
        const auto found = std::ranges::lower_bound(input.patches, key, surface_detail::key_less{},
                                                    [](const auto& row) { return row.patch->data().key; });
        return found != input.patches.end() && found->patch->data().key == key ? &*found : nullptr;
    }
};

namespace {

class effective_session final : public acquisition_source {
  public:
    effective_session(std::shared_ptr<const effective_source_data> data, const space_scope& scope,
                      const effective_session_options& options, std::string digest)
        : data_(std::move(data)), roles_(scope.roles.begin(), scope.roles.end()), limits_(scope.limits),
          scope_digest_(std::move(digest)), scope_(scope),
          budget_(options.shared_budget ? options.shared_budget
                                        : std::make_shared<surface_page_budget>(limits_.page_reads)),
          scene_admission_(options.scene_admission) {
        scope_.roles = roles_;
        scope_.space_ids.reset();
        if (options.discovery_surfaces)
            discovery_.emplace(options.discovery_surfaces->begin(), options.discovery_surfaces->end());
    }

    std::string_view snapshot_id() const noexcept override { return data_->snapshot; }
    std::string_view root_sha256() const noexcept override { return data_->input.digest; }
    std::int32_t pages_read() const noexcept override { return 0; }
    bool vouches_for_patch_digests() const noexcept override { return true; }
    const acquisition_reservations& reserved() const noexcept override { return reserved_; }

    acquisition_observation<acquisition_discovery> find() noexcept override {
        return {guarded_effective<acquisition_discovery>([&] {
                    found_patches found;
                    try {
                        membership_rect window{};
                        require(scope_rectangle(scope_, window));
                        std::vector<patch_key_view> selected;
                        const effective_surface* last = nullptr;
                        std::optional<surface_slot_rect> paint;
                        for (const auto& row : data_->patches) {
                            require(budget_->before_metadata());
                            const auto id = row.surface->ground.id;
                            if ((discovery_ && !discovery_->contains(id)) ||
                                std::ranges::find(roles_, static_cast<surface_role>(row.surface->ground.role)) ==
                                    roles_.end())
                                continue;
                            if (last != row.surface) {
                                last = row.surface;
                                paint.reset();
                                if (const auto* target = row.paint_target)
                                    paint = paint_search_cells(window, {last->ground.frame, last->pose},
                                                               {target->ground.frame, target->pose});
                            }
                            const auto& patch = row.input->patch->data();
                            if (paint) {
                                surface_slot_rect cells{};
                                require(patch_cells(patch, cells));
                                if (!cells.overlaps(*paint))
                                    continue;
                            } else if (!window.touches(row.bounds)) {
                                continue;
                            }
                            const auto key = patch.key;
                            reserve(key);
                            selected.push_back(key);
                        }
                        for (const auto key : selected)
                            found.patches.push_back(serve(key));
                    } catch (const limit_reached& error) {
                        if (error.detail.reason == reason::out_of_memory)
                            reject(error.detail);
                        found = {};
                        found.status = find_status::capacity_exceeded;
                        if (error.detail.budget().view() == "MaxWindowRecords")
                            found.capacity = error.detail;
                    }
                    return acquisition_discovery{std::move(found), snapshot_id(), scope_digest_};
                }),
                0};
    }

    acquisition_observation<patch_answer> read(patch_key_view key) noexcept override {
        return {guarded_effective<patch_answer>([&] {
                    require(budget_->before_metadata());
                    reserve(key);
                    return serve(key);
                }),
                0};
    }

    lattice_result<std::optional<effective_surface>> surface(std::string_view id) noexcept override {
        if (auto error = budget_->before_metadata())
            return std::move(*error);
        const auto at = data_->surfaces.find(id);
        return at == data_->surfaces.end() ? std::nullopt : std::optional(*at->second);
    }

    lattice_result<std::optional<std::span<const surface_incident_record>>>
    incidents(patch_key_view key) noexcept override {
        using answer = std::optional<std::span<const surface_incident_record>>;
        return guarded_effective<answer>([&] {
            incidents_.clear();
            if (const auto* bound = data_->patch(key)) {
                require(budget_->before_metadata(data_->index.size()));
                incidents_ = data_->index.touching(key, bound->bounds);
            }
            return answer(incidents_);
        });
    }

    lattice_result<std::span<const surface_incident_record>> over(const membership_rect& window) noexcept override {
        return guarded_effective<std::span<const surface_incident_record>>([&] {
            require(budget_->before_metadata(data_->index.size()));
            incidents_ = data_->index.over(window);
            return std::span<const surface_incident_record>(incidents_);
        });
    }

    lattice_result<bool> meets(const surface_patch& patch) noexcept override {
        return guarded_effective<bool>([&] {
            membership_rect window{};
            require(scope_rectangle(scope_, window));
            const auto* bound = data_->patch(patch.data().key);
            return bound && window.touches(bound->bounds);
        });
    }

  private:
    void reserve(patch_key_view key) {
        if (reserved_.contains(key))
            return;
        if (reserved_.size() >= static_cast<std::size_t>(limits_.candidate_patches))
            generated_limit();
        if (scene_admission_)
            scene_admission_->before_patch(key);
        reserved_.insert({std::string(key.surface_id), key.slot_x, key.slot_z});
    }

    patch_answer serve(patch_key_view key) {
        if (!served_.contains(key)) {
            constexpr std::int64_t max_window_records = 1536;
            auto next = records_charged_;
            if (const auto* patch = data_->context_patch(key))
                next += static_cast<std::int64_t>(patch->patch->data().records.size());
            if (next > max_window_records)
                throw limit_reached(refusal(refusal_reason::work_capacity_exceeded)
                                        .budget("MaxWindowRecords")
                                        .actual_count(next)
                                        .limit(max_window_records));
            served_.insert({std::string(key.surface_id), key.slot_x, key.slot_z});
            records_charged_ = next;
        }
        surface_page_key owned{std::string(key.surface_id), key.slot_x, key.slot_z};
        if (const auto* bounded = data_->patch(key))
            return {std::move(owned),
                    surface_patch_status::present,
                    std::shared_ptr<const surface_patch>(data_->owner, bounded->input->patch),
                    std::string(bounded->input->digest),
                    {}};
        return {std::move(owned), surface_patch_status::known_empty, {}, {}, {}};
    }

    std::shared_ptr<const effective_source_data> data_;
    std::vector<surface_role> roles_;
    space_query_limits limits_;
    std::string scope_digest_;
    space_scope scope_;
    std::shared_ptr<surface_page_budget> budget_;
    scene_acquisition_admission* scene_admission_;
    std::optional<std::set<std::string, ordinal_less>> discovery_;
    acquisition_reservations reserved_;
    acquisition_reservations served_;
    std::vector<surface_incident_record> incidents_;
    std::int64_t records_charged_ = 0;
};

void validate_input(const effective_source_input& input) {
    if (const auto error = validate_surface_digest(input.digest))
        reject(*error);
    if (std::ranges::adjacent_find(input.patches, [](const auto& a, const auto& b) {
            return a.patch && b.patch && key_compare(a.patch->data().key, b.patch->data().key) >= 0;
        }) != input.patches.end())
        reject(refusal(reason::order_invalid).field_path("Patches"));
    if (std::ranges::adjacent_find(input.record_poses, [](const auto& a, const auto& b) {
            return ordinal_compare(a.id, b.id) >= 0;
        }) != input.record_poses.end())
        reject(refusal(reason::order_invalid).field_path("RecordPoses"));
}

/// None when the patch is not here. Every row has a patch.
const surface_patch_view* patch_of(std::span<const effective_patch_input> patches, patch_key_view key) {
    const auto before = [](const patch_key_view& a, const patch_key_view& b) { return key_compare(a, b) < 0; };
    const auto key_of = [](const effective_patch_input& input) { return input.patch->data().key; };
    const auto row = std::ranges::lower_bound(patches, key, before, key_of);
    return row == patches.end() || key_of(*row) != key ? nullptr : &row->patch->data();
}

} // namespace

lattice_result<effective_source> effective_source::build(effective_source_input input,
                                                         std::shared_ptr<const void> owner,
                                                         std::span<const std::string_view> excluded) noexcept {
    return guarded_effective<effective_source>([&] {
        if (!owner)
            reject(refusal(reason::schema_value_required).field_path("EffectiveContext"));
        validate_input(input);
        auto data = std::make_shared<effective_source_data>(input, std::move(owner));
        const std::set<std::string_view, ordinal_less> hidden(excluded.begin(), excluded.end());
        surface_lookup all;
        for (const auto& surface : input.surfaces) {
            if (blank(surface.ground.id))
                reject(refusal(reason::schema_value_required).field_path("SurfaceId"));
            if (!all.try_emplace(surface.ground.id, &surface).second)
                reject(refusal(reason::identity_duplicate).surface_id(surface.ground.id).subject_kind("surface"));
            if (!hidden.contains(surface.ground.id))
                data->surfaces.emplace(surface.ground.id, &surface);
        }
        const effective_source_geometry::surface_lookup lookup = [&](std::string_view id) -> const effective_surface& {
            const auto at = all.find(id);
            if (at == all.end())
                reject(refusal(reason::reference_missing).surface_id(id).field_path("Surface"));
            return *at->second;
        };
        stored_records names([&](patch_key_view key) { return patch_of(input.patches, key); });
        const effective_source_geometry::record_lookup stored = [&](const record_ref& reference) {
            return names.find(reference);
        };
        const fp::FpScope scope;
        const effective_source_geometry geometry(scope, lookup, stored, input.record_poses);
        for (const auto& row : input.patches) {
            if (!row.patch)
                reject(refusal(reason::schema_value_required).field_path("Patch"));
            const auto& patch = row.patch->data();
            if (hidden.contains(patch.key.surface_id))
                continue;
            if (auto error = validate_surface_digest(row.digest))
                reject(*error);
            const auto& descriptor = lookup(patch.key.surface_id);
            const auto target = descriptor.ground.role == static_cast<std::uint8_t>(surface_role::paint_override) &&
                                        descriptor.paint_target
                                    ? all.find(*descriptor.paint_target)
                                    : all.end();
            data->patches.push_back(
                {&row, geometry.patch(patch), &descriptor, target == all.end() ? nullptr : target->second});
        }
        std::vector<effective_record_extent> records;
        for (const auto& row : data->patches) {
            const auto& patch = row.input->patch->data();
            for (const auto& record : patch.records) {
                // The ground that any other record names may not be here.
                if (!record_counts(row.input->held, record.id))
                    continue;
                if (auto bounds = geometry.record(record))
                    records.push_back({{record.id, patch.key}, *bounds});
            }
        }
        data->index = effective_record_index(std::move(records));
        return effective_source(std::move(data));
    });
}

effective_session_result effective_source::open(const space_scope& scope,
                                                const effective_session_options& options) const noexcept {
    return guarded_effective<std::unique_ptr<acquisition_source>>([&]() -> std::unique_ptr<acquisition_source> {
        if (const auto error = check_scope(scope))
            reject(*error);
        auto digest = scope_digest(scope);
        if (const auto* error = std::get_if<refusal>(&digest))
            reject(*error);
        return std::make_unique<effective_session>(data_, scope, options,
                                                   std::move(*std::get_if<std::string>(&digest)));
    });
}

std::string_view effective_source::snapshot_id() const noexcept { return data_->snapshot; }
std::string_view effective_source::root_sha256() const noexcept { return data_->input.digest; }
bool effective_source::has_surfaces() const noexcept { return !data_->surfaces.empty(); }
bool effective_source::owns_surface(std::string_view id) const noexcept { return data_->surfaces.contains(id); }
std::span<const effective_record_pose> effective_source::record_poses() const noexcept {
    return data_->input.record_poses;
}

std::span<const space_storey> effective_source::storeys() const noexcept { return data_->input.storeys; }
effective_patch_rows effective_source::patches() const noexcept {
    return {data_->input.patches, data_->input.of_scene};
}

} // namespace khaoz::worlddata::map
