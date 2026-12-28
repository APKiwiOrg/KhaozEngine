#include "membership_record_index.hpp"

#include <algorithm>
#include <numeric>

namespace khaoz::worlddata::map {

std::optional<membership_index_storage> membership_record_index::measure(const map_effective_view& view,
                                                                         std::size_t bytes) noexcept {
    auto remaining = bytes;
    constexpr auto witness_bytes = sizeof(const topology_record*) + sizeof(std::size_t);
    if (!reserve_membership_bytes(view.records.size(), witness_bytes, remaining) ||
        !reserve_membership_bytes(view.surfaces.size(), sizeof(std::size_t), remaining))
        return std::nullopt;
    std::size_t count = 0;
    for (const auto& read : view.reads) {
        if (read.status != surface_patch_status::present || read.payload == nullptr)
            continue;
        const auto size = read.payload->data().records.size();
        if (!reserve_membership_bytes(size, sizeof(space_indexed_record), remaining))
            return std::nullopt;
        count += size;
    }
    const auto lookup_bytes = (view.records.size() + view.surfaces.size()) * sizeof(std::size_t);
    return membership_index_storage{bytes - remaining, count, lookup_bytes};
}

std::variant<membership_record_index, membership_prepare_failure>
membership_record_index::build(const map_effective_view& view, std::size_t byte_limit) {
    const auto storage = measure(view, byte_limit);
    if (!storage)
        return membership_prepare_failure{membership_prepare_status::capacity_exceeded, {}};
    membership_record_index index;
    index.by_reference_.reserve(storage->patch_records);
    for (const auto& read : view.reads) {
        if (read.status != surface_patch_status::present || read.payload == nullptr)
            continue;
        const auto start = index.by_reference_.size();
        for (const auto& record : read.payload->data().records)
            index.by_reference_.push_back({read.key, &record});
        std::ranges::sort(std::span{index.by_reference_}.subspan(start), [](const auto& a, const auto& b) {
            const auto order = ordinal_compare(a.record->id, b.record->id);
            return order != 0 ? order < 0 : a.record < b.record;
        });
    }
    index.witness_by_id_.resize(view.records.size());
    std::iota(index.witness_by_id_.begin(), index.witness_by_id_.end(), std::size_t{0});
    std::ranges::sort(index.witness_by_id_, {}, [&](auto i) { return std::pair{view.records[i].reference.id, i}; });
    index.surfaces_by_id_.resize(view.surfaces.size());
    std::iota(index.surfaces_by_id_.begin(), index.surfaces_by_id_.end(), std::size_t{0});
    std::ranges::sort(index.surfaces_by_id_, {}, [&](auto i) { return std::pair{view.surfaces[i].ground.id, i}; });
    const auto bound = index.bind(view);
    index.witness_order_.reserve(view.records.size());
    for (const auto& row : view.records)
        index.witness_order_.push_back(bound.record(row.reference).record);
    return index;
}

map_effective_view membership_record_index::bind(const map_effective_view& view) const noexcept {
    auto indexed = view;
    indexed.record_index = std::span<const space_indexed_record>{by_reference_};
    indexed.witness_by_id = witness_by_id_;
    indexed.surfaces_by_id = surfaces_by_id_;
    return indexed;
}

} // namespace khaoz::worlddata::map
