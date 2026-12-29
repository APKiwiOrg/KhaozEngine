#include "surface_storage_index.hpp"

#include "refusal_error.hpp"
#include "surface_manifest_overlap.hpp"

#include <algorithm>
#include <limits>
#include <new>
#include <set>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using namespace surface_detail;
using reason = refusal_reason;

struct manifest_row {
    directory_page_ref ref;
    std::int32_t index;
};

void validate_manifest(std::span<const manifest_row> manifest, std::span<const std::string_view> surfaces) {
    const std::set<std::string_view> known(surfaces.begin(), surfaces.end());
    for (const auto& row : manifest) {
        const auto& page = row.ref;
        if (blank(page.surface_id))
            reject(refusal(reason::schema_value_required)
                       .field_path("$.surfaceId")
                       .surface_id(std::string_view(page.surface_id)));
        if (!page.covers.valid())
            reject(refusal(reason::bounds_invalid).field_path("$.covers"));
        if (auto failure = validate_surface_digest(page.sha256))
            reject(*failure);
        if (!known.contains(page.surface_id))
            reject(refusal(reason::reference_missing)
                       .field_path("surfaceStorage")
                       .surface_id(std::string_view(page.surface_id))
                       .expected_hash(std::string_view(page.sha256))
                       .subject_kind("surface"));
    }

    std::vector<ordered_page_rect> rectangles;
    for (std::size_t first = 0; first < manifest.size();) {
        rectangles.clear();
        auto end = first;
        do {
            rectangles.push_back({manifest[end].ref.covers, manifest[end].index});
            ++end;
        } while (end < manifest.size() && manifest[end].ref.surface_id == manifest[first].ref.surface_id);
        if (auto overlap = first_directory_overlap(manifest[first].ref.surface_id, rectangles))
            reject(*overlap);
        first = end;
    }
}

std::vector<directory_page_ref> build_manifest(std::vector<directory_page_ref> refs,
                                               std::span<const std::string_view> surfaces) {
    if (std::cmp_greater(refs.size(), std::numeric_limits<std::int32_t>::max()))
        reject(refusal(reason::work_capacity_exceeded).field_path("surfaceStorage"));

    std::vector<manifest_row> ordered;
    ordered.reserve(refs.size());
    for (std::size_t i = 0; i < refs.size(); ++i)
        ordered.push_back({std::move(refs[i]), static_cast<std::int32_t>(i)});
    std::ranges::sort(ordered, [](const auto& a, const auto& b) {
        if (a.ref.surface_id != b.ref.surface_id)
            return ordinal_less{}(a.ref.surface_id, b.ref.surface_id);
        return std::tie(a.ref.covers.min_z, a.ref.covers.min_x, a.index) <
               std::tie(b.ref.covers.min_z, b.ref.covers.min_x, b.index);
    });
    validate_manifest(ordered, surfaces);
    for (std::size_t i = 0; i < refs.size(); ++i)
        refs[i] = std::move(ordered[i].ref);
    return refs;
}

} // namespace

surface_result<surface_storage_index>
surface_storage_index::make(std::vector<directory_page_ref> manifest, std::span<const std::string_view> surfaces,
                            std::vector<resident_surface_directory>&& directories,
                            std::vector<resident_surface_index>&& indexes) noexcept {
    try {
        surface_storage_index result;
        result.directory_ = build_manifest(std::move(manifest), surfaces);
        result.lookup_.build(result.directory_);
        for (auto& page : directories) {
            if (!result.directories_
                     .try_emplace(std::move(page.sha256),
                                  read_directory_page{std::move(page.surface), page.covers, std::move(page.pages)})
                     .second)
                return refusal(reason::identity_duplicate);
        }
        for (auto& page : indexes) {
            if (!result.read_index_pages_
                     .try_emplace(page.sha256,
                                  read_index_page{std::move(page.surface), page.covers, page.entries.size()})
                     .second)
                return refusal(reason::identity_duplicate);
            for (auto& entry : page.entries.rows_) {
                if (!result.entries_.try_emplace(entry.key, std::move(entry)).second)
                    return refusal(reason::identity_duplicate)
                        .patch(entry.key.view())
                        .subject_kind("surface index key")
                        .expected_hash(std::string_view(page.sha256));
            }
        }
        return result;
    } catch (const refusal_error& failure) {
        return failure.detail;
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (...) {
        return refusal(reason::document_read_failed);
    }
}

surface_patch_status surface_storage_index::status_of(patch_key_view key) const noexcept {
    if (const auto entry = entries_.find(key); entry != entries_.end())
        return entry->second.loaded ? surface_patch_status::present : surface_patch_status::unloaded;
    const auto* parent = lookup_.containing(directory_, key);
    if (!parent)
        return surface_patch_status::known_empty;
    const auto directory = directories_.find(parent->sha256);
    if (directory == directories_.end() || directory->second.surface != parent->surface_id ||
        directory->second.covers != parent->covers)
        return surface_patch_status::unloaded;
    for (const auto& page : directory->second.pages) {
        if (!page.covers.contains(key.slot_x, key.slot_z))
            continue;
        const auto known = read_index_pages_.find(page.sha256);
        if (known == read_index_pages_.end() || known->second.surface != parent->surface_id ||
            known->second.covers != page.covers || !std::cmp_equal(known->second.entries, page.entry_count))
            return surface_patch_status::unloaded;
    }
    return surface_patch_status::known_empty;
}

std::optional<refusal> surface_storage_index::covering(std::string_view surface, surface_slot_rect range,
                                                       surface_page_budget* budget,
                                                       const covering_surface_page& visit) const noexcept {
    try {
        return visit_covering(surface, range, budget, visit);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (...) {
        return refusal(reason::document_read_failed);
    }
}

} // namespace khaoz::worlddata::map
