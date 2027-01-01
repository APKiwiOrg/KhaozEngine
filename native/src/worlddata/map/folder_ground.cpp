#include "folder_ground.hpp"

#include "answer_errors.hpp"
#include "refusal_error.hpp"
#include "resident_pages.hpp"
#include "scene_acquisition_admission.hpp"
#include "surface_finding.hpp"
#include "surface_incidence.hpp"
#include "surface_ranges.hpp"
#include "surface_scope.hpp"

#include <algorithm>
#include <map>
#include <new>
#include <string>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

/// What the tables over these patches, records and floors take until they have said which record touches which patch.
constexpr std::uint64_t table_bytes(std::size_t patches, std::size_t records, std::size_t floors) noexcept {
    constexpr std::uint64_t patch = 2 * sizeof(const surface_patch*) + 2 * sizeof(std::size_t) +
                                    4 * sizeof(membership_rect) + 2 * sizeof(std::vector<std::uint32_t>) +
                                    2 * sizeof(std::uint32_t);
    return patches * patch + records * 3 * (sizeof(resident_records::row) + 4 * sizeof(std::uint32_t)) +
           floors * sizeof(ground_surface);
}

/// What a row of a session takes, in the set of reserved patches or in one of its two tables.
std::uint64_t row_bytes(patch_key_view key) noexcept {
    return sizeof(surface_page_key) + sizeof(std::vector<surface_incident_record>) + 64 + key.surface_id.size();
}

class folder_session final : public acquisition_source {
  public:
    folder_session(std::shared_ptr<folder_scene_loads> loads, const space_scope& scope, const ground_options& options,
                   std::string digest)
        : loads_(std::move(loads)), roles_(scope.roles.begin(), scope.roles.end()), wanted_(scope), scope_(scope),
          floors_(options.floors.begin(), options.floors.end()),
          budget_(options.shared_budget ? options.shared_budget
                                        : std::make_shared<surface_page_budget>(scope.limits.page_reads)),
          admission_(options.scene_admission), scope_digest_(std::move(digest)), kept_(loads_->budget()) {
        scope_.roles = roles_;
    }

    std::string_view snapshot_id() const noexcept override { return loads_->world_digest(); }
    std::string_view root_sha256() const noexcept override { return loads_->world_digest(); }
    const acquisition_reservations& reserved() const noexcept override { return reserved_; }
    std::int32_t pages_read() const noexcept override { return 0; }
    bool vouches_for_patch_digests() const noexcept override { return true; }

    acquisition_observation<acquisition_discovery> find() noexcept override;
    acquisition_observation<patch_answer> read(patch_key_view key) noexcept override;
    lattice_result<std::optional<effective_surface>> surface(std::string_view id) noexcept override;
    lattice_result<std::optional<std::span<const surface_incident_record>>>
    incidents(patch_key_view key) noexcept override;
    lattice_result<bool> meets(const surface_patch& patch) noexcept override;

  private:
    /// Every way in which a question can end.
    template <typename Result, typename Work> lattice_result<Result> answered(const Work& work) noexcept {
        try {
            return work();
        } catch (const limit_reached& reached) {
            return reached.detail;
        } catch (const not_exact& error) {
            return error.status;
        } catch (const refusal_error& error) {
            return error.detail;
        } catch (const scene_refused& ended) {
            return ended.detail.value_or(refusal(reason::storage_read_changed));
        } catch (const budget_exceeded&) {
            return out_of_room();
        } catch (...) {
            return refusal(reason::out_of_memory);
        }
    }
    [[nodiscard]] refusal out_of_room() const noexcept {
        try {
            return loads_->no_room();
        } catch (...) {
            return refusal(reason::out_of_memory);
        }
    }

    using candidates = std::map<patch_key_view, const folder_patch*, surface_detail::key_less>;

    [[nodiscard]] found_patches find_all();
    void find_on(const map_surface& floor, const membership_rect& world, candidates& found, found_patches& result);
    void reserve(patch_key_view key);
    [[nodiscard]] patch_answer payload(const folder_patch& patch);
    /// The rule of the search for one patch, without its filters.
    [[nodiscard]] bool under_window(const surface_patch& patch);
    /// Finds what touches the asked patch and every other one under the window that this session has given and that
    /// nobody has asked about yet. Nobody asks about a patch beside the window.
    void find_touching(const surface_page_key& wanted);

    std::shared_ptr<folder_scene_loads> loads_;
    std::vector<surface_role> roles_;
    wanted_patches wanted_;
    space_scope scope_;
    /// All of them stand in one place, and the window of the scope lies in the metres of that place.
    std::vector<const map_surface*> floors_;
    std::shared_ptr<surface_page_budget> budget_;
    scene_acquisition_admission* admission_;
    std::string scope_digest_;
    acquisition_reservations reserved_;
    /// The patches that were given, and what touches each of them once somebody has asked.
    std::map<surface_page_key, const folder_patch*, surface_detail::key_less> served_;
    std::map<surface_page_key, std::vector<surface_incident_record>, surface_detail::key_less> touching_;
    growing_room kept_;
};

void folder_session::reserve(patch_key_view key) {
    if (reserved_.contains(key))
        return;
    const auto limit = scope_.limits.candidate_patches;
    if (reserved_.size() >= static_cast<std::size_t>(std::max(limit, 0)))
        throw limit_reached(refusal(reason::work_capacity_exceeded)
                                .budget("MaxCandidatePatches")
                                .actual_count(static_cast<std::int64_t>(reserved_.size()) + 1)
                                .limit(limit));
    if (admission_)
        admission_->before_patch(key);
    kept_.charge(row_bytes(key));
    reserved_.insert({std::string(key.surface_id), key.slot_x, key.slot_z});
}

patch_answer folder_session::payload(const folder_patch& patch) {
    const auto key = patch.key();
    // A scene takes the storeys out of map.json, and a folder has them in its squares.
    for (const auto& record : patch.patch.data().records)
        if (const auto* prism = std::get_if<prism_domain>(&record.value);
            prism && !prism->storey_id.value_or("").empty())
            not_in_this_step("Storeys");
    const surface_page_key name{std::string(key.surface_id), key.slot_x, key.slot_z};
    if (!served_.contains(name)) {
        // That it was given, and later what touches it.
        kept_.charge(2 * row_bytes(key));
        served_.emplace(name, &patch);
    }
    if (admission_) {
        admission_->require_source(patch.source_bytes);
        admission_->record_source(patch.source_bytes);
    }
    return {name,
            surface_patch_status::present,
            std::shared_ptr<const surface_patch>(loads_, &patch.patch),
            patch.resource.digest,
            {}};
}

void folder_session::find_on(const map_surface& floor, const membership_rect& world, candidates& found,
                             found_patches& result) {
    const auto id = floor.ground.id;
    surface_slot_rect cells{};
    require(window_cells(world, floor.ground.frame, cells));
    const auto slots = slots_of(cells);
    const auto window = loads_->rows().homes_of(floor, slots);
    const auto squares = loads_->settled([&](folder_scene_rows& rows) { return rows.present(window, patch_parts); });
    free_slots empty(slots, *budget_);
    std::size_t looked_at = 0;
    for (const auto square : squares) {
        const auto* here = loads_->settled(
            [&](folder_scene_rows& rows) { return row_answer<const square_ground*>(rows.ground(square)); });
        if (here == nullptr)
            continue;
        for (const auto& patch : here->patches) {
            const auto key = patch->key();
            if (key.surface_id != id || !slots.contains(key.slot_x, key.slot_z))
                continue;
            // As many patches as a page of an index holds are one visit.
            if (looked_at++ % static_cast<std::size_t>(max_surface_page_entries) == 0)
                require(budget_->before_visit());
            surface_slot_rect slot{};
            require(slot_range(key, slot));
            empty.subtract(slot);
            const auto entry = index_entry_of(patch->patch.data());
            if (!entry.cells.overlaps(cells) || !wanted_(entry, floor))
                continue;
            if (found.size() >= static_cast<std::size_t>(std::max(scope_.limits.candidate_patches, 0)))
                throw limit_reached(refusal(reason::work_capacity_exceeded)
                                        .budget("MaxCandidatePatches")
                                        .actual_count(static_cast<std::int64_t>(found.size()) + 1)
                                        .limit(scope_.limits.candidate_patches));
            found.emplace(key, patch.get());
        }
    }
    for (const auto& range : empty.ranges())
        result.known_empty.push_back({std::string(id), range});
}

found_patches folder_session::find_all() {
    found_patches result;
    try {
        membership_rect world;
        require(scope_rectangle(scope_, world));
        candidates found;
        for (const auto* floor : floors_) {
            require(budget_->before_metadata());
            if (std::ranges::find(roles_, static_cast<surface_role>(floor->ground.role)) == roles_.end())
                continue;
            require(budget_->before_range());
            find_on(*floor, world, found, result);
        }
        for (const auto& [key, patch] : found) {
            reserve(key);
            result.patches.push_back(payload(*patch));
        }
        return result;
    } catch (const limit_reached& reached) {
        result = {};
        result.status = find_status::capacity_exceeded;
        result.capacity = reached.detail;
        return result;
    }
}

acquisition_observation<acquisition_discovery> folder_session::find() noexcept {
    return {answered<acquisition_discovery>(
                [&] { return acquisition_discovery{find_all(), snapshot_id(), scope_digest_}; }),
            0};
}

acquisition_observation<patch_answer> folder_session::read(patch_key_view key) noexcept {
    return {answered<patch_answer>([&]() -> patch_answer {
                reserve(key);
                require(budget_->before_range());
                surface_slot_rect slot{};
                require(slot_range(key, slot));
                const auto* patch = loads_->settled([&](folder_scene_rows& rows) { return rows.patch(key); });
                if (patch != nullptr)
                    return payload(*patch);
                surface_page_key name{std::string(key.surface_id), key.slot_x, key.slot_z};
                // Nothing stands there, and so nothing touches it either.
                if (!touching_.contains(name)) {
                    kept_.charge(row_bytes(key));
                    touching_.try_emplace(name);
                }
                return {std::move(name), surface_patch_status::known_empty, {}, {}, {}};
            }),
            0};
}

lattice_result<std::optional<effective_surface>> folder_session::surface(std::string_view id) noexcept {
    return answered<std::optional<effective_surface>>([&]() -> std::optional<effective_surface> {
        require(budget_->before_metadata());
        const auto* floor = loads_->settled([&](folder_scene_rows& rows) { return rows.surface(id); });
        if (floor == nullptr)
            return std::nullopt;
        const auto& row = *floor->row;
        effective_surface result{floor->ground, {}, {}, {}, {}};
        if (row.paint_target_surface_id)
            result.paint_target = *row.paint_target_surface_id;
        if (row.semantic_sha256)
            result.semantic_digest = *row.semantic_sha256;
        if (row.indoor_span) {
            const auto& span = *row.indoor_span;
            if (!span.parent_space || !span.parent_space->id || !span.parent_space->anchor)
                reject(refusal(reason::schema_value_required).surface_id(id).field_path("IndoorSpan.ParentSpace"));
            result.indoor = space_indoor_span{span.id ? std::string_view(*span.id) : std::string_view{},
                                              {*span.parent_space->id, span.parent_space->anchor->view()},
                                              span.lower_offset_units,
                                              span.upper_offset_units,
                                              space_domain_tags(std::span(span.domain_tags))};
        }
        return result;
    });
}

bool folder_session::under_window(const surface_patch& patch) {
    const auto id = patch.data().key.surface_id;
    const auto* floor = loads_->settled([&](folder_scene_rows& rows) { return rows.surface(id); });
    if (floor == nullptr)
        reject(refusal(reason::reference_missing).surface_id(id).field_path("Surface"));
    const auto& places = loads_->rows().places();
    const auto searched = floors_.empty() ? 0U : places.of(floors_.front()->ground.id);
    return window_meets(scope_, searched, patch, floor->ground.frame, places);
}

lattice_result<bool> folder_session::meets(const surface_patch& patch) noexcept {
    return answered<bool>([&] { return under_window(patch); });
}

void folder_session::find_touching(const surface_page_key& wanted) {
    const auto is_asked = [&](const surface_page_key& name, const surface_patch& patch) {
        return !touching_.contains(name) && (name == wanted || under_window(patch));
    };
    std::vector<const folder_patch*> asked;
    asked.reserve(served_.size());
    for (const auto& [name, patch] : served_)
        if (is_asked(name, patch->patch))
            asked.push_back(patch);
    const auto near = loads_->settled([&](folder_scene_rows& rows) { return rows.around(asked); });
    std::size_t rows = 0;
    for (const auto* patch : near)
        rows += patch->patch.data().records.size();
    const budget_room tables(loads_->budget(), table_bytes(near.size(), rows, loads_->rows().floor_count()));
    std::vector<const surface_patch*> patches;
    patches.reserve(near.size());
    for (const auto* patch : near)
        patches.push_back(&patch->patch);
    const resident_records records(std::move(patches), loads_->rows().known_floors());
    growing_room lists(loads_->budget());
    const incidence_limits limits{.before_growth = [&](std::uint64_t bytes) { lists.charge(bytes); }};
    const auto incidents = incident_rows(records, limits, loads_->rows().places());
    const auto all = records.rows();
    for (std::size_t place = 0; place < records.patches().size(); ++place) {
        const auto key = records.patches()[place]->data().key;
        const surface_page_key name{std::string(key.surface_id), key.slot_x, key.slot_z};
        // The squares around any other patch were not read, so a list for it would have gaps.
        if (!served_.contains(name) || !is_asked(name, *records.patches()[place]))
            continue;
        std::uint64_t bytes = incidents[place].size() * sizeof(surface_incident_record);
        for (const auto row : incidents[place])
            bytes += all[row].record->id.size() + records.patches()[all[row].patch]->data().key.surface_id.size();
        kept_.charge(bytes);
        auto& list = touching_[name];
        list.reserve(incidents[place].size());
        for (const auto row : incidents[place]) {
            const auto anchor = records.patches()[all[row].patch]->data().key;
            list.push_back(
                {std::string(all[row].record->id), {std::string(anchor.surface_id), anchor.slot_x, anchor.slot_z}});
        }
    }
}

lattice_result<std::optional<std::span<const surface_incident_record>>>
folder_session::incidents(patch_key_view key) noexcept {
    using rows = std::optional<std::span<const surface_incident_record>>;
    return answered<rows>([&]() -> rows {
        const surface_page_key name{std::string(key.surface_id), key.slot_x, key.slot_z};
        if (served_.contains(name) && !touching_.contains(name))
            find_touching(name);
        const auto found = touching_.find(name);
        return found == touching_.end() ? rows{} : rows(found->second);
    });
}

} // namespace

const map_surface* folder_ground::surface(std::string_view id) const {
    try {
        return loads_->settled([&](folder_scene_rows& rows) { return rows.surface(id); });
    } catch (const scene_refused& ended) {
        reject(ended.detail.value_or(refusal(reason::storage_read_changed)));
    }
}

ground_session folder_ground::open(const space_scope& scope, const ground_options& options) const noexcept {
    try {
        if (auto refused = check_scope(scope))
            return *std::move(refused);
        // The rooms of a patch come with the records that touch it, which find does not look up in this step.
        if (scope.space_ids)
            return refusal(reason::prefab_state_unreadable).operation("FolderScene").field_path("SpaceIds");
        // A scope has the metres of one place, so it says nothing about floors of another one.
        const auto& places = loads_->rows().places();
        const auto elsewhere = [&](const map_surface* floor) {
            return places.of(floor->ground.id) != places.of(options.floors.front()->ground.id);
        };
        if (std::ranges::any_of(options.floors, elsewhere))
            return refusal(reason::acquisition_contract_mismatch).operation("FolderGround").field_path("Floors");
        auto digest = scope_digest(scope);
        if (auto* error = std::get_if<refusal>(&digest))
            return std::move(*error);
        return std::make_unique<folder_session>(loads_, scope, options, std::get<std::string>(std::move(digest)));
    } catch (...) {
        return refusal(reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
