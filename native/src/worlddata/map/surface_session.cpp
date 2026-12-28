#include "surface_session.hpp"

#include "map_text.hpp"
#include "refusal_error.hpp"
#include "surface_ranges.hpp"
#include "surface_scope.hpp"

#include "../tiles/byte_codec.hpp"

#include <algorithm>
#include <new>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

/// C#'s MapSurfaceCapacityException.
struct limit_reached final : std::exception {
    explicit limit_reached(refusal error) noexcept : detail(std::move(error)) {}

    refusal detail;
};

/// C#'s MapExactOverflowException.
struct not_exact final : std::exception {
    explicit not_exact(exact_status value) noexcept : status(value) {}

    exact_status status;
};

void require(const std::optional<refusal>& reached) {
    if (reached)
        throw limit_reached(*reached);
}

void require(exact_status status) {
    if (status != exact_status::ok)
        throw not_exact(status);
}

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

surface_storage_failure unreadable(surface_storage_failure failure) {
    if (failure.detail && failure.detail->reason == reason::out_of_memory)
        throw std::bad_alloc();
    return failure;
}

std::string_view text_of(const std::vector<std::byte>& bytes) noexcept {
    const void* data = bytes.data();
    return {static_cast<const char*>(data), bytes.size()};
}

/// The first field in which the index and the patch disagree, as MapStoredSurfaceSource.Payload compares them.
std::string_view differing_field(const surface_patch_view& patch, const surface_index_entry& entry) {
    surface_slot_rect cells{};
    require(patch_cells(patch, cells));
    if (cells != entry.cells)
        return "Cells";
    const auto [low, high] = std::ranges::minmax(patch.heights);
    if (low != entry.min_height_units)
        return "MinHeightUnits";
    if (high != entry.max_height_units)
        return "MaxHeightUnits";

    std::vector<patch_key_view> owners;
    owners.reserve(patch.corner_dependencies.size());
    for (const auto& dependency : patch.corner_dependencies)
        owners.push_back(dependency.owner);
    std::ranges::sort(owners, surface_detail::key_less{});
    const auto repeated = std::ranges::unique(owners);
    owners.erase(repeated.begin(), repeated.end());
    if (!std::ranges::equal(owners, entry.dependencies, {}, {}, &surface_page_key::view))
        return "Dependencies";

    std::vector<std::string_view> records;
    records.reserve(patch.records.size());
    for (const auto& record : patch.records)
        records.push_back(record.id);
    std::ranges::sort(records, ordinal_less{});
    return std::ranges::equal(records, entry.record_ids) ? std::string_view() : "RecordIds";
}

using patch_read = std::variant<patch_cell::content, surface_storage_failure>;

/// Reads the file of an entry and holds it against everything that the index says about it.
patch_read read_payload(const surface_folder_source& files, const surface_index_entry& entry) {
    const auto corrupt = [&](refusal detail) {
        if (!detail.has(refusal_field::patch))
            detail.patch(entry.key.view());
        return unreadable({surface_patch_status::corrupt, std::move(detail)});
    };
    auto read = files.read(surface_file_kind::patch, entry.payload_sha256);
    if (auto* failure = std::get_if<surface_storage_failure>(&read)) {
        if (failure->detail)
            return corrupt(*failure->detail);
        return *failure;
    }
    auto decoded = decode_surface_patch(text_of(*std::get_if<std::vector<std::byte>>(&read)), entry.key.view());
    if (const auto* failure = std::get_if<patch_error>(&decoded))
        return corrupt(failure->first);
    auto& patch = *std::get_if<surface_patch>(&decoded);
    const auto digest = surface_patch_digest(patch);
    if (const auto* refused = std::get_if<refusal>(&digest))
        return corrupt(*refused);
    const auto actual = tiles::digest_hex(*std::get_if<digest256>(&digest));
    std::string_view field = "SemanticSha256";
    if (actual == entry.semantic_sha256) {
        try {
            field = differing_field(patch.data(), entry);
        } catch (const not_exact&) {
            return surface_storage_failure{surface_patch_status::corrupt, {}};
        }
    }
    if (field.empty())
        return std::make_shared<const surface_patch>(std::move(patch));
    return corrupt(refusal(field == "SemanticSha256" ? reason::digest_mismatch : reason::authored_value_mismatch)
                       .surface_id(std::string_view(entry.key.surface_id))
                       .field_path(field)
                       .expected_hash(std::string_view(entry.semantic_sha256))
                       .actual_hash(std::string_view(actual)));
}

} // namespace

surface_session::surface_session(map_lease lease, const space_scope& scope)
    : lease_(std::move(lease)), roles_(scope.roles.begin(), scope.roles.end()), scope_(scope),
      budget_(scope.limits.page_reads), files_(lease_.picture().folder) {
    scope_.roles = roles_;
    if (scope.space_ids)
        spaces_.insert(scope.space_ids->begin(), scope.space_ids->end());
}

surface_session_result surface_session::open(map_lease lease, const space_scope& scope) noexcept {
    if (auto refused = check_scope(scope))
        return *std::move(refused);
    try {
        return std::unique_ptr<surface_session>(new surface_session(std::move(lease), scope));
    } catch (...) {
        return refusal(reason::out_of_memory);
    }
}

surface_session::page_result<directory_content> surface_session::directory(const directory_page_ref& page) {
    using content = directory_cell::content;
    using answer = std::variant<content, surface_patch_status>;
    const auto& all = lease_.picture().pages.directory();
    const auto* cell = lease_.directory(static_cast<std::size_t>(&page - all.data()));
    return cell->get([&]() -> answer {
        require(budget_.before_read());
        auto read = files_.read(surface_file_kind::directory, page.sha256);
        if (auto* failure = std::get_if<surface_storage_failure>(&read))
            return unreadable(std::move(*failure)).status;
        auto decoded = decode_surface_directory(text_of(*std::get_if<std::vector<std::byte>>(&read)), page);
        if (auto* refused = std::get_if<refusal>(&decoded))
            return unreadable({surface_patch_status::corrupt, std::move(*refused)}).status;
        auto made =
            std::make_shared<const directory_content>(std::move(*std::get_if<decoded_directory_page>(&decoded)));
        ++pages_read_;
        return made;
    });
}

surface_session::page_result<index_content> surface_session::index(std::string_view surface,
                                                                   const directory_content& pages, std::size_t row) {
    using content = index_cell::content;
    using answer = std::variant<content, surface_patch_status>;
    const auto& page = pages.pages.rows()[row];
    return pages.indexes[row]->get([&]() -> answer {
        require(budget_.before_read());
        auto read = files_.read(surface_file_kind::index, page.sha256);
        if (auto* failure = std::get_if<surface_storage_failure>(&read))
            return unreadable(std::move(*failure)).status;
        auto decoded = decode_surface_index(text_of(*std::get_if<std::vector<std::byte>>(&read)), page, surface);
        if (auto* refused = std::get_if<refusal>(&decoded))
            return unreadable({surface_patch_status::corrupt, std::move(*refused)}).status;
        auto made = std::make_shared<const index_content>(std::move(*std::get_if<decoded_index_page>(&decoded)));
        ++pages_read_;
        return made;
    });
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
    reserved_.insert({std::string(key.surface_id), key.slot_x, key.slot_z});
}

patch_answer surface_session::payload(const candidate& found) {
    const auto& entry = *found.entry;
    served_[entry.key] = std::span(entry.incident_records);
    auto read = found.cell->get([&] { return read_payload(files_, entry); });
    patch_answer result{entry.key, surface_patch_status::present, {}, entry.semantic_sha256, {}};
    if (auto* failure = std::get_if<surface_storage_failure>(&read)) {
        result.status = failure->status;
        result.finding = std::move(failure->detail);
    } else {
        result.patch = std::move(*std::get_if<patch_cell::content>(&read));
    }
    return result;
}

void surface_session::find_on(const map_surface& surface, const membership_rect& world, candidates& found,
                              found_patches& result) {
    const auto id = surface.ground.id;
    surface_slot_rect cells{};
    require(window_cells(world, surface.ground.frame, cells));
    const auto slots = slots_of(cells);
    free_slots empty(slots, budget_);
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
        require(budget_.before_visit());
        const auto content = directory(page);
        if (const auto* status = std::get_if<surface_patch_status>(&content)) {
            missing(page.covers, *status);
            return std::nullopt;
        }
        const auto& pages = **std::get_if<std::shared_ptr<const directory_content>>(&content);
        for (std::size_t row = 0; row < pages.pages.size(); ++row) {
            if (!pages.pages.rows()[row].covers.overlaps(slots))
                continue;
            require(budget_.before_visit());
            visit_index(pages, row);
        }
        return std::nullopt;
    };
    require(lease_.picture().pages.visit_covering(id, slots, &budget_, visit));
    for (const auto& range : empty.ranges())
        result.known_empty.push_back({std::string(id), range});
}

lattice_result<found_patches> surface_session::find() noexcept {
    return guarded<found_patches>([&]() -> found_patches {
        found_patches result;
        try {
            membership_rect world;
            require(scope_rectangle(scope_, world));
            candidates found;
            for (const auto& surface : lease_.picture().surfaces) {
                require(budget_.before_metadata());
                if (std::ranges::find(roles_, static_cast<surface_role>(surface.ground.role)) == roles_.end())
                    continue;
                require(budget_.before_range());
                find_on(surface, world, found, result);
            }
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
    require(budget_.before_range());
    surface_slot_rect slot{};
    require(slot_range(key, slot));
    std::optional<candidate> found;
    // A page that cannot be read ends the walk, and any refusal stops it.
    const refusal ended(reason::storage_read_changed);
    const auto visit = [&](const directory_page_ref& page) -> std::optional<refusal> {
        require(budget_.before_visit());
        const auto content = directory(page);
        if (const auto* status = std::get_if<surface_patch_status>(&content)) {
            result.status = *status;
            return ended;
        }
        const auto& pages = **std::get_if<std::shared_ptr<const directory_content>>(&content);
        for (std::size_t row = 0; row < pages.pages.size(); ++row) {
            if (!pages.pages.rows()[row].covers.contains(key.slot_x, key.slot_z))
                continue;
            require(budget_.before_visit());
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
    const auto stopped = lease_.picture().pages.visit_covering(key.surface_id, slot, &budget_, visit);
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
    if (auto reached = budget_.before_metadata())
        return *std::move(reached);
    return lease_.surface(id);
}

std::optional<std::span<const surface_incident_record>> surface_session::incidents(patch_key_view key) const noexcept {
    const auto found = served_.find(key);
    return found == served_.end() ? std::nullopt : found->second;
}

} // namespace khaoz::worlddata::map
