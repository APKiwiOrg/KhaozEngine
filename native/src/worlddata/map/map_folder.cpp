#include "map_folder.hpp"

#include "folder_digests.hpp"
#include "folder_numbers.hpp"
#include "folder_refusal.hpp"
#include "model_digests.hpp"
#include "refusal_error.hpp"
#include "root_surfaces.hpp"
#include "verified_assets.hpp"

#include "../json/js_escape.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <memory>
#include <variant>

namespace khaoz::worlddata::map {
namespace {

/// A start page of another form is one that a merge or an edit has left, so only a rebuild helps.
folder_failure start_failure(folder_failure answer) noexcept {
    switch (answer.fault) {
    case folder_fault::missing:
    case folder_fault::over_limit:
    case folder_fault::other_version:
    case folder_fault::over_budget:
    case folder_fault::out_of_memory:
        break;
    default:
        answer.fault = folder_fault::rebuild_needed;
    }
    return answer;
}

folder_answer<start_page> open_start(const folder_source& source, folder_budget& budget) {
    budget_scope charged(budget);
    const auto file = source.start(budget);
    if (const auto* failure = std::get_if<folder_failure>(&file))
        return start_failure(*failure);
    auto page = folder_guarded({folder_kind::world}, [&]() -> folder_answer<start_page> {
        return read_start_page(std::get<folder_bytes>(file), budget);
    });
    if (const auto* failure = std::get_if<folder_failure>(&page))
        // A page that names a file over its limit is refused for that file, and every other answer is about the page.
        return failure->file.kind == folder_kind::world ? start_failure(*failure) : *failure;
    charged.keep(std::get<start_page>(page).retained_bytes());
    return page;
}

std::optional<file_ref> numbered(const std::vector<numbered_file>& files, std::int64_t n) noexcept {
    const auto found = std::ranges::lower_bound(files, n, {}, &numbered_file::n);
    return found != files.end() && found->n == n ? std::optional(found->file) : std::nullopt;
}

/// Reads a named file. A wrong one may be the work of a save since the start page was read.
folder_answer<folder_bytes> read_named(const folder_source& source, const file_ref& revision, const folder_file& file,
                                       const file_ref& expected, folder_budget& budget) noexcept {
    auto found = source.read(file, expected, budget);
    auto* failure = std::get_if<folder_failure>(&found);
    if (failure == nullptr)
        return found;
    const auto fault = failure->fault;
    if (fault != folder_fault::missing && fault != folder_fault::wrong_length && fault != folder_fault::wrong_hash)
        return found;
    const auto changed = source.start_changed(revision, budget);
    // Nobody may call a file damaged before it is known that no save ran.
    if (const auto* unknown = std::get_if<folder_failure>(&changed))
        return *unknown;
    if (const auto* newer = std::get_if<bool>(&changed); newer != nullptr && *newer)
        failure->fault = folder_fault::newer_revision;
    return found;
}

/// The boxes of a model as a page writes them, and nothing for a model whose shape cannot be read.
std::optional<short_digest> boxes_of(model_digests& digests, const model_entry& row, std::string_view id) {
    try {
        return digest_bytes<short_digest>(row.prefab ? digests.prefab_boxes(id) : digests.asset_boxes(id));
    } catch (const refusal_error& refused) {
        if (refused.detail.reason == refusal_reason::out_of_memory)
            throw;
        return std::nullopt;
    }
}

} // namespace

folder_answer<map_folder> map_folder::open(std::string_view directory, folder_budget& budget) noexcept {
    const folder_file name{folder_kind::settings};
    return folder_guarded(name, [&]() -> folder_answer<map_folder> {
        budget_scope charged(budget);
        auto source = folder_source::open(directory);
        if (const auto* failure = std::get_if<folder_failure>(&source))
            return *failure;
        auto& files = std::get<folder_source>(source);
        auto opened = open_start(files, budget);
        if (const auto* failure = std::get_if<folder_failure>(&opened))
            return *failure;
        auto& start = std::get<start_page>(opened);
        const auto start_bytes = start.retained_bytes();
        const auto read = read_named(files, start.revision, name, start.settings, budget);
        if (const auto* failure = std::get_if<folder_failure>(&read))
            return *failure;
        const auto& bytes = std::get<folder_bytes>(read);
        folder_settings settings(bytes, start.map_id, budget);
        charged.keep(start_bytes + settings.retained_bytes());
        return map_folder(std::move(files), std::move(start), std::move(settings));
    });
}

std::string map_folder::world_digest() const {
    std::vector<std::string> texts;
    std::vector<placed_digest> regions;
    texts.reserve(start_.regions.size());
    regions.reserve(start_.regions.size());
    for (const auto& region : start_.regions)
        if (region.digest)
            regions.push_back({region.place, texts.emplace_back(hex_text(*region.digest))});
    const fp::FpScope scope;
    return map::world_digest(scope, settings_.digest(), regions);
}

std::uint64_t map_folder::retained_bytes() const noexcept {
    return start_.retained_bytes() + settings_.retained_bytes();
}

folder_answer<folder_bytes> map_folder::read(const folder_file& file, const file_ref& expected,
                                             folder_budget& budget) const noexcept {
    return read_named(source_, start_.revision, file, expected, budget);
}

template <typename Page, typename Read>
folder_answer<std::optional<Page>> map_folder::page(const folder_file& name, const std::optional<file_ref>& file,
                                                    folder_budget& budget, const Read& read_page) const noexcept {
    return folder_guarded(name, [&]() -> folder_answer<std::optional<Page>> {
        if (!file)
            return std::nullopt;
        budget_scope charged(budget);
        auto found = read(name, *file, budget);
        if (const auto* failure = std::get_if<folder_failure>(&found))
            return *failure;
        std::optional<Page> page(read_page(std::get<folder_bytes>(std::move(found))));
        charged.keep(page->retained_bytes());
        return page;
    });
}

folder_answer<std::optional<region_page>> map_folder::region(square_place region,
                                                             folder_budget& budget) const noexcept {
    const auto* entry = start_.region(region);
    return page<region_page>(
        {folder_kind::region, region}, entry == nullptr ? std::nullopt : entry->region, budget,
        [&](const folder_bytes& file) { return read_region_page(file, region, start_.map_id, budget); });
}

folder_answer<std::optional<reach_page>> map_folder::reach(square_place region, folder_budget& budget) const noexcept {
    const auto* entry = start_.region(region);
    return page<reach_page>(
        {folder_kind::reach, region}, entry == nullptr ? std::nullopt : entry->reach, budget,
        [&](folder_bytes&& file) { return read_reach_page(std::move(file), region, start_.map_id, budget); });
}

folder_answer<std::optional<models_page>> map_folder::models(folder_budget& budget) const noexcept {
    return page<models_page>({folder_kind::models}, start_.models, budget, [&](folder_bytes&& file) {
        return read_models_page(std::move(file), start_.map_id, budget);
    });
}

std::optional<folder_failure> map_folder::check_models(const verified_assets& assets, folder_budget& budget) noexcept {
    const folder_file name{folder_kind::models};
    const auto answer = folder_guarded(name, [&]() -> folder_answer<bool> {
        const budget_scope charged(budget);
        const auto read = models(budget);
        if (const auto* failure = std::get_if<folder_failure>(&read))
            return *failure;
        const auto& page = std::get<std::optional<models_page>>(read);
        if (!page)
            return true;
        const auto charge = [&](std::uint64_t bytes) {
            if (!budget.charge(bytes))
                throw budget_exceeded{};
        };
        const fp::FpScope scope;
        model_digests digests(scope, assets);
        for (std::size_t at = 0; at < page->models.size(); ++at) {
            const auto& row = page->models[at];
            // The name and the digest that stay, and the lists of a model while it is hashed.
            charge(256 + 2 * row.id.size());
            const auto id = canonical_decoded(row.id);
            const auto refuse = [&](folder_fault fault) {
                folder_failure failure{fault, name};
                // The head of the page stands on the first line.
                failure.line = at + 2;
                failure.names =
                    std::make_shared<const failure_names>(failure_names{{row.prefab ? "prefab" : "asset", id}});
                return failure;
            };
            const auto* prefab = row.prefab ? assets.find_prefab(id) : nullptr;
            const auto* asset = row.prefab ? nullptr : assets.graph().find_asset(id);
            if (prefab == nullptr && asset == nullptr)
                return refuse(folder_fault::missing_target);
            charge(prefab != nullptr ? 256 * prefab->children.size()
                                     : 32 * (asset->support_resource_ids.size() + asset->light_resource_ids.size()));
            if (boxes_of(digests, row, id) != row.boxes)
                return refuse(folder_fault::models_changed);
        }
        return true;
    });
    const auto* failure = std::get_if<folder_failure>(&answer);
    models_unchecked_ = failure != nullptr;
    return failure == nullptr ? std::nullopt : std::optional(*failure);
}

folder_answer<std::optional<places_page>> map_folder::places(square_place region,
                                                             folder_budget& budget) const noexcept {
    const auto* entry = start_.region(region);
    return page<places_page>(
        {folder_kind::places, region}, entry == nullptr ? std::nullopt : entry->places, budget,
        [&](folder_bytes&& file) { return read_places_page(std::move(file), region, start_.map_id, budget); });
}

folder_answer<std::optional<ids_page>> map_folder::ids(std::int64_t n, folder_budget& budget) const noexcept {
    return page<ids_page>({folder_kind::ids, {}, n}, numbered(start_.ids, n), budget, [&](folder_bytes&& file) {
        return read_ids_page(std::move(file), n, start_.map_id, budget);
    });
}

folder_answer<std::optional<numbers_page>> map_folder::numbers_with(std::int64_t number,
                                                                    folder_budget& budget) const noexcept {
    folder_file name{folder_kind::numbers};
    std::optional<file_ref> file;
    if (const auto given = given_by(number)) {
        name = {folder_kind::region_numbers, region_of(given->square)};
        const auto* entry = start_.region(name.place);
        file = entry == nullptr ? std::nullopt : entry->numbers;
    } else if (number >= 1 && number <= settings_.old_mark()) {
        name.n = number / page_numbers;
        file = numbered(start_.numbers, name.n);
    }
    return page<numbers_page>(name, file, budget, [&](folder_bytes&& bytes) {
        auto found = read_numbers_page(std::move(bytes), name, start_.map_id, budget);
        if (name.kind == folder_kind::numbers && !found.numbers.empty() &&
            found.numbers.back().number > settings_.old_mark()) {
            folder_failure answer{folder_fault::number_refused, name, file};
            answer.number = found.numbers.back().number;
            throw folder_refused(answer);
        }
        return found;
    });
}

folder_answer<std::vector<name_home>> map_folder::find_name(std::string_view name,
                                                            folder_budget& budget) const noexcept {
    return folder_guarded({folder_kind::world}, [&]() -> folder_answer<std::vector<name_home>> {
        std::string quoted("\"");
        json::append_escaped(quoted, name);
        quoted.push_back('"');
        std::vector<name_home> homes;
        for (const auto n : id_buckets_of(name, start_.id_buckets)) {
            const budget_scope charged(budget);
            const auto answer = ids(n, budget);
            if (const auto* failure = std::get_if<folder_failure>(&answer))
                return *failure;
            const auto& found = std::get<std::optional<ids_page>>(answer);
            if (!found)
                continue;
            const auto less = [](std::string_view a, std::string_view b) { return canonical_order(a, b) < 0; };
            for (const auto& row : std::ranges::equal_range(found->ids, quoted, less, &id_entry::id))
                homes.push_back({row.square, row.kind, row.kept});
        }
        return homes;
    });
}

} // namespace khaoz::worlddata::map
