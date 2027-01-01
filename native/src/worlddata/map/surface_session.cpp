#include "surface_session.hpp"

#include "scene_acquisition_admission.hpp"

#include "answer_errors.hpp"
#include "paint_window_search.hpp"
#include "refusal_error.hpp"
#include "root_surfaces.hpp"
#include "surface_ranges.hpp"
#include "surface_scope.hpp"

#include "../tiles/byte_codec.hpp"

#include <algorithm>
#include <new>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

template <typename Keys> void require_room(const Keys& keys, std::int32_t limit) {
    const auto used = static_cast<std::int64_t>(keys.size());
    if (used >= limit)
        throw limit_reached(
            refusal(reason::work_capacity_exceeded).budget("MaxCandidatePatches").actual_count(used + 1).limit(limit));
}

template <typename Result, typename Work> lattice_result<Result> guarded(const Work& work) noexcept {
    try {
        return work();
    } catch (const limit_reached& reached) {
        return reached.detail;
    } catch (const not_exact& error) {
        return error.status;
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (...) {
        return refusal(reason::out_of_memory);
    }
}

/// MapSurfaceQuery.Subtract, with the pieces in C#'s order.
class free_slots {
  public:
    free_slots(surface_slot_rect whole, surface_page_budget& budget) : ranges_{whole}, budget_(budget) {}

    void subtract(surface_slot_rect cut) {
        for (auto i = ranges_.size(); i-- > 0;) {
            const auto range = ranges_[i];
            if (!range.overlaps(cut))
                continue;
            ranges_.erase(ranges_.begin() + static_cast<std::ptrdiff_t>(i));
            const auto x0 = std::max(range.min_x, cut.min_x);
            const auto x1 = std::min(range.max_x, cut.max_x);
            const auto z0 = std::max(range.min_z, cut.min_z);
            const auto z1 = std::min(range.max_z, cut.max_z);
            add({range.min_x, range.min_z, x0, range.max_z});
            add({x1, range.min_z, range.max_x, range.max_z});
            add({x0, range.min_z, x1, z0});
            add({x0, z1, x1, range.max_z});
        }
    }
    [[nodiscard]] const std::vector<surface_slot_rect>& ranges() const noexcept { return ranges_; }

  private:
    void add(surface_slot_rect piece) {
        if (!piece.valid())
            return;
        require(budget_.before_range());
        ranges_.push_back(piece);
    }

    std::vector<surface_slot_rect> ranges_;
    surface_page_budget& budget_;
};

} // namespace

surface_session::surface_session(generation_files files, const space_scope& scope,
                                 const surface_session_options& options)
    : files_(std::move(files)), roles_(scope.roles.begin(), scope.roles.end()), scope_(scope),
      local_budget_(scope.limits.page_reads), shared_budget_(options.shared_budget),
      charge_skipped_rows_(options.charge_skipped_rows), scene_admission_(options.scene_admission),
      payloads_(options.payloads) {
    if (options.discovery_rows)
        discovery_rows_.emplace(options.discovery_rows->begin(), options.discovery_rows->end());
    scope_.roles = roles_;
    if (scope.space_ids)
        spaces_.insert(scope.space_ids->begin(), scope.space_ids->end());
}

surface_session_result surface_session::open(map_lease lease, const space_scope& scope,
                                             const surface_session_options& options) noexcept {
    if (auto refused = check_scope(scope))
        return *std::move(refused);
    if (options.discovery_rows) {
        const auto rows = *options.discovery_rows;
        const auto count = lease.picture().surfaces.size();
        if ((!rows.empty() && rows.back() >= count) ||
            std::ranges::adjacent_find(rows, std::greater_equal{}) != rows.end())
            return refusal(reason::order_invalid).field_path("DiscoverySurfaces");
    }
    auto files = generation_files::open(std::move(lease));
    if (const auto* refused = std::get_if<refusal>(&files))
        return *refused;
    try {
        return std::unique_ptr<surface_session>(
            new surface_session(std::move(*std::get_if<generation_files>(&files)), scope, options));
    } catch (...) {
        return refusal(reason::out_of_memory);
    }
}

page_answer<directory_content> surface_session::directory(const directory_page_ref& page) {
    payloads_.record(surface_file_kind::directory, page.sha256);
    page_account account{&budget(), 0};
    auto answer = files_.directory(static_cast<std::size_t>(&page - files_.index().directory().data()), account);
    pages_read_ += account.read;
    return answer;
}

page_answer<index_content> surface_session::index(std::string_view surface, const directory_content& pages,
                                                  std::size_t row) {
    payloads_.record(surface_file_kind::index, pages.pages.rows()[row].sha256);
    page_account account{&budget(), 0};
    auto answer = files_.page(surface, pages, row, account);
    pages_read_ += account.read;
    return answer;
}

bool surface_session::wanted(const surface_index_entry& entry, const map_surface& surface) const {
    const auto& frame = surface.ground.frame;
    const auto metres = [&](std::int32_t units) {
        exact_value height;
        exact_value result;
        require(exact_value::make(units, 1, height));
        require(frame_metres(frame, height, result));
        return result;
    };
    const auto exact = [](float value) {
        exact_value result;
        require(exact_value::from_single(value, result));
        return result;
    };
    const auto low = metres(entry.min_height_units);
    const auto high = metres(entry.max_height_units);
    if (scope_.min_y && high < exact(*scope_.min_y))
        return false;
    if (scope_.max_y && low > exact(*scope_.max_y))
        return false;
    if (!scope_.space_ids)
        return true;
    const auto asked = [&](std::string_view id) { return spaces_.contains(id); };
    if (std::ranges::any_of(entry.space_ids, asked))
        return true;
    const auto& span = surface.row->indoor_span;
    return span && span->parent_space && span->parent_space->id && asked(*span->parent_space->id);
}

void surface_session::reserve(patch_key_view key) {
    if (reserved_.contains(key))
        return;
    require_room(reserved_, scope_.limits.candidate_patches);
    if (scene_admission_)
        scene_admission_->before_patch(key);
    reserved_.insert({std::string(key.surface_id), key.slot_x, key.slot_z});
}

patch_answer surface_session::payload(const candidate& found) {
    const auto& entry = *found.entry;
    served_[entry.key] = std::span(entry.incident_records);
    payloads_.record(surface_file_kind::patch, entry.payload_sha256);
    auto read = files_.patch(entry, *found.cell);
    // C# counts the file on every read, also where this side still holds the patch.
    if (scene_admission_) {
        const auto bytes = files_.patch_file_bytes(entry.payload_sha256);
        scene_admission_->require_source(bytes);
        scene_admission_->record_source(bytes);
    }
    patch_answer result{entry.key, surface_patch_status::present, {}, entry.semantic_sha256, {}};
    if (auto* failure = std::get_if<surface_storage_failure>(&read)) {
        result.status = failure->status;
        result.finding = std::move(failure->detail);
    } else {
        result.patch = std::move(*std::get_if<patch_content_cell::content>(&read));
    }
    return result;
}

namespace {

std::optional<surface_slot_rect> paint_cells(const map_lease& lease, const map_surface& surface,
                                             const membership_rect& world, const paint_window_search* paint) {
    if (surface.ground.role != static_cast<std::uint8_t>(surface_role::paint_override) || surface.row == nullptr ||
        !surface.row->paint_target_surface_id)
        return std::nullopt;
    const auto* target = lease.surface(*surface.row->paint_target_surface_id);
    if (target == nullptr)
        return std::nullopt;
    if (paint == nullptr)
        return paint_search_cells(world, {surface.ground.frame, {}}, {target->ground.frame, {}});
    return paint_search_cells(paint->world, {surface.ground.frame, paint->pose_of(paint->context, surface.ground.id)},
                              {target->ground.frame, paint->pose_of(paint->context, target->ground.id)});
}

} // namespace

void surface_session::find_on(const map_surface& surface, const membership_rect& world, candidates& found,
                              found_patches& result, const paint_window_search* paint) {
    const auto id = surface.ground.id;
    surface_slot_rect cells{};
    if (const auto changed = paint_cells(lease(), surface, world, paint))
        cells = *changed;
    else
        require(window_cells(world, surface.ground.frame, cells));
    const auto slots = slots_of(cells);
    free_slots empty(slots, budget());
    const auto missing = [&](surface_slot_rect covers, surface_patch_status status) {
        result.unavailable.push_back({{std::string(id), covers.min_x, covers.min_z}, status, {}, {}, {}});
        empty.subtract(covers);
    };
    const auto visit_index = [&](const directory_content& pages, std::size_t row) {
        const auto& page = pages.pages.rows()[row];
        const auto content = index(id, pages, row);
        if (const auto* status = std::get_if<surface_patch_status>(&content))
            return missing(page.covers, *status);
        const auto& entries = **std::get_if<std::shared_ptr<const index_content>>(&content);
        for (std::size_t i = 0; i < entries.entries.size(); ++i) {
            const auto& entry = entries.entries.rows()[i];
            if (!slots.contains(entry.key.slot_x, entry.key.slot_z))
                continue;
            surface_slot_rect slot{};
            require(slot_range(entry.key.view(), slot));
            empty.subtract(slot);
            if (!entry.cells.overlaps(cells) || !wanted(entry, surface))
                continue;
            require_room(found, scope_.limits.candidate_patches);
            found.emplace(entry.key.view(), candidate{&entry, &entries.patches[i]});
        }
    };
    const auto visit = [&](const directory_page_ref& page) -> std::optional<refusal> {
        require(budget().before_visit());
        const auto content = directory(page);
        if (const auto* status = std::get_if<surface_patch_status>(&content)) {
            missing(page.covers, *status);
            return std::nullopt;
        }
        const auto& pages = **std::get_if<std::shared_ptr<const directory_content>>(&content);
        for (std::size_t row = 0; row < pages.pages.size(); ++row) {
            if (!pages.pages.rows()[row].covers.overlaps(slots))
                continue;
            require(budget().before_visit());
            visit_index(pages, row);
        }
        return std::nullopt;
    };
    require(files_.index().visit_covering(id, slots, &budget(), visit));
    for (const auto& range : empty.ranges())
        result.known_empty.push_back({std::string(id), range});
}

void surface_session::find_owned(const membership_rect& world, candidates& found, found_patches& result,
                                 const paint_window_search* paint) {
    const auto& rows = lease().picture().surfaces;
    const auto accept = [&](const map_surface& surface) {
        if (std::ranges::find(roles_, static_cast<surface_role>(surface.ground.role)) == roles_.end())
            return;
        require(budget().before_range());
        find_on(surface, world, found, result, paint);
    };
    if (discovery_rows_) {
        std::size_t next = 0;
        for (const auto row : *discovery_rows_) {
            require(budget().before_metadata(charge_skipped_rows_ ? row - next + 1 : 1));
            accept(rows[row]);
            next = row + 1;
        }
        if (charge_skipped_rows_)
            require(budget().before_metadata(rows.size() - next));
    } else {
        for (const auto& row : rows) {
            require(budget().before_metadata());
            accept(row);
        }
    }
}

lattice_result<found_patches> surface_session::find() noexcept { return find(nullptr); }

lattice_result<found_patches> surface_session::find(const paint_window_search& paint) noexcept { return find(&paint); }

lattice_result<found_patches> surface_session::find(const paint_window_search* paint) noexcept {
    return guarded<found_patches>([&]() -> found_patches {
        found_patches result;
        try {
            membership_rect world;
            require(scope_rectangle(scope_, world));
            candidates found;
            find_owned(world, found, result, paint);
            for (const auto& [key, entry] : found) {
                reserve(key);
                auto read = payload(entry);
                auto& list = read.status == surface_patch_status::present ? result.patches : result.unavailable;
                list.push_back(std::move(read));
            }
            result.status = result.unavailable.empty() ? find_status::complete : find_status::incomplete;
            return result;
        } catch (const limit_reached& reached) {
            result = {};
            result.status = find_status::capacity_exceeded;
            result.capacity = reached.detail;
            return result;
        }
    });
}

patch_answer surface_session::answer(patch_key_view key) {
    patch_answer result{
        {std::string(key.surface_id), key.slot_x, key.slot_z}, surface_patch_status::known_empty, {}, {}, {}};
    require(budget().before_range());
    surface_slot_rect slot{};
    require(slot_range(key, slot));
    std::optional<candidate> found;
    // A page that cannot be read ends the walk, and any refusal stops it.
    const refusal ended(reason::storage_read_changed);
    const auto visit = [&](const directory_page_ref& page) -> std::optional<refusal> {
        require(budget().before_visit());
        const auto content = directory(page);
        if (const auto* status = std::get_if<surface_patch_status>(&content)) {
            result.status = *status;
            return ended;
        }
        const auto& pages = **std::get_if<std::shared_ptr<const directory_content>>(&content);
        for (std::size_t row = 0; row < pages.pages.size(); ++row) {
            if (!pages.pages.rows()[row].covers.contains(key.slot_x, key.slot_z))
                continue;
            require(budget().before_visit());
            const auto held = index(page.surface_id, pages, row);
            if (const auto* status = std::get_if<surface_patch_status>(&held)) {
                result.status = *status;
                return ended;
            }
            const auto& entries = **std::get_if<std::shared_ptr<const index_content>>(&held);
            const auto rows = entries.entries.rows();
            const auto at = std::ranges::lower_bound(rows, key, surface_detail::key_less{},
                                                     [](const surface_index_entry& entry) { return entry.key.view(); });
            if (at != rows.end() && at->key.view() == key)
                found = candidate{&*at, &entries.patches[static_cast<std::size_t>(at - rows.begin())]};
        }
        return std::nullopt;
    };
    const auto stopped = files_.index().visit_covering(key.surface_id, slot, &budget(), visit);
    if (result.status != surface_patch_status::known_empty)
        return result;
    require(stopped);
    return found ? payload(*found) : result;
}

lattice_result<patch_answer> surface_session::read(patch_key_view key) noexcept {
    return guarded<patch_answer>([&] {
        reserve(key);
        auto result = answer(key);
        const bool empty = result.status == surface_patch_status::known_empty;
        served_.try_emplace(result.key, empty ? record_rows(std::in_place) : record_rows());
        return result;
    });
}

std::variant<const map_surface*, refusal> surface_session::surface(std::string_view id) noexcept {
    if (auto reached = budget().before_metadata())
        return *std::move(reached);
    return lease().surface(id);
}

std::optional<std::span<const surface_incident_record>> surface_session::incidents(patch_key_view key) const noexcept {
    const auto found = served_.find(key);
    return found == served_.end() ? std::nullopt : found->second;
}

} // namespace khaoz::worlddata::map
