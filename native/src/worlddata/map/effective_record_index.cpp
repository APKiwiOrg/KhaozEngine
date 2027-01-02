#include "effective_record_index.hpp"

#include <algorithm>
#include <array>

namespace khaoz::worlddata::map {
namespace {

constexpr std::size_t record_leaf = 8;

membership_rect union_rect(membership_rect left, membership_rect right) noexcept {
    return {{std::min(left.minimum.x, right.minimum.x), std::min(left.minimum.z, right.minimum.z)},
            {std::max(left.maximum.x, right.maximum.x), std::max(left.maximum.z, right.maximum.z)}};
}

bool incident_less(const surface_incident_record& left, const surface_incident_record& right) noexcept {
    const auto order = key_compare(left.anchor.view(), right.anchor.view());
    return order == 0 ? ordinal_less{}(left.id, right.id) : order < 0;
}

} // namespace

effective_record_index::effective_record_index(std::vector<effective_record_extent> records)
    : rows_(std::move(records)) {
    if (!rows_.empty())
        build(0, rows_.size(), true);
}

void effective_record_index::build(std::size_t first, std::size_t last, bool by_x) {
    auto extent = rows_[first].bounds;
    for (std::size_t index = first + 1; index < last; ++index)
        extent = union_rect(extent, rows_[index].bounds);
    const auto at = nodes_.size();
    nodes_.push_back({extent, first, last, 0});
    if (last - first <= record_leaf)
        return;
    const auto middle = first + (last - first) / 2;
    auto rows = std::span(rows_).subspan(first, last - first);
    const auto before = [&](const effective_record_extent& a, const effective_record_extent& b) {
        const auto order = by_x ? a.bounds.minimum.x <=> b.bounds.minimum.x : a.bounds.minimum.z <=> b.bounds.minimum.z;
        return order == 0 ? compare_record_ref(a.reference, b.reference) < 0 : order < 0;
    };
    std::ranges::sort(rows, before);
    build(first, middle, !by_x);
    nodes_[at].right = nodes_.size();
    build(middle, last, !by_x);
}

template <typename Counts>
std::vector<surface_incident_record> effective_record_index::collect(const membership_rect& extent,
                                                                     const Counts& counts) const {
    std::vector<surface_incident_record> result;
    if (nodes_.empty())
        return result;
    std::array<std::size_t, 64> pending{};
    std::size_t count = 1;
    while (count != 0) {
        const auto at = pending[--count];
        const auto& branch = nodes_[at];
        if (!branch.extent.touches(extent))
            continue;
        if (branch.right != 0) {
            pending[count++] = branch.right;
            pending[count++] = at + 1;
            continue;
        }
        for (std::size_t index = branch.first; index < branch.last; ++index) {
            const auto& [record, bounds] = rows_[index];
            if (counts(record) && bounds.touches(extent))
                result.push_back({std::string(record.id),
                                  {std::string(record.anchor.surface_id), record.anchor.slot_x, record.anchor.slot_z}});
        }
    }
    std::ranges::sort(result, incident_less);
    const auto duplicate = [](const surface_incident_record& a, const surface_incident_record& b) {
        return a.anchor == b.anchor && a.id == b.id;
    };
    const auto repeated = std::ranges::unique(result, duplicate);
    result.erase(repeated.begin(), repeated.end());
    return result;
}

std::vector<surface_incident_record> effective_record_index::touching(patch_key_view anchor,
                                                                      const membership_rect& extent) const {
    return collect(extent, [&](const record_ref& record) { return record.anchor != anchor; });
}

std::vector<surface_incident_record> effective_record_index::over(const membership_rect& extent) const {
    return collect(extent, [](const record_ref&) { return true; });
}

} // namespace khaoz::worlddata::map
