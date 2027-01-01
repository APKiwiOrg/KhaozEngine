#include "resident_records.hpp"

#include "map_text.hpp"
#include "refusal_error.hpp"
#include "surface_pages.hpp"

#include <algorithm>
#include <limits>
#include <new>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

std::vector<const surface_patch*> pointers_to(std::span<const surface_patch> patches) {
    std::vector<const surface_patch*> pointers;
    pointers.reserve(patches.size());
    for (const auto& patch : patches)
        pointers.push_back(&patch);
    return pointers;
}

} // namespace

resident_records::resident_records(std::span<const surface_patch> patches, std::vector<ground_surface> surfaces)
    : resident_records(pointers_to(patches), std::move(surfaces)) {}

resident_records::resident_records(std::vector<const surface_patch*> patches, std::vector<ground_surface> surfaces)
    : surfaces_(std::move(surfaces)), patches_(std::move(patches)) {
    std::ranges::sort(patches_, surface_detail::key_less{}, [](const auto* patch) { return patch->data().key; });

    starts_.reserve(patches_.size() + 1);
    for (const auto* patch : patches_) {
        starts_.push_back(rows_.size());
        for (const auto& record : patch->data().records)
            rows_.push_back({&record, static_cast<std::uint32_t>(starts_.size() - 1)});
    }
    starts_.push_back(rows_.size());
    if (rows_.size() > std::numeric_limits<std::uint32_t>::max())
        throw std::bad_alloc();

    by_id_.resize(rows_.size());
    for (std::size_t i = 0; i < by_id_.size(); ++i)
        by_id_[i] = static_cast<std::uint32_t>(i);
    std::ranges::sort(by_id_, {}, [&](std::uint32_t i) { return std::tuple(rows_[i].patch, rows_[i].record->id, i); });
}

std::span<const resident_records::row> resident_records::rows_of(std::size_t patch) const noexcept {
    return std::span(rows_).subspan(starts_[patch], starts_[patch + 1] - starts_[patch]);
}

std::optional<std::size_t> resident_records::find(const record_ref& reference) const noexcept {
    const auto key = [](const auto* patch) { return patch->data().key; };
    const auto patch = std::ranges::lower_bound(patches_, reference.anchor, surface_detail::key_less{}, key);
    if (patch == patches_.end() || key(*patch) != reference.anchor)
        return std::nullopt;
    const auto at = static_cast<std::size_t>(patch - patches_.begin());
    const auto ids = std::span(by_id_).subspan(starts_[at], starts_[at + 1] - starts_[at]);
    const auto id = [&](std::uint32_t i) { return rows_[i].record->id; };
    const auto found = std::ranges::lower_bound(ids, reference.id, {}, id);
    if (found == ids.end() || id(*found) != reference.id)
        return std::nullopt;
    return *found;
}

const ground_frame& resident_records::frame(std::string_view surface) const {
    const auto found = std::ranges::lower_bound(surfaces_, surface, ordinal_less{}, &ground_surface::id);
    if (found == surfaces_.end() || found->id != surface)
        reject(refusal(refusal_reason::reference_missing).surface_id(surface).subject_kind("surface"));
    return found->frame;
}

} // namespace khaoz::worlddata::map
