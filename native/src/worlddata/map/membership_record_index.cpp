#include "membership_record_index.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {

std::variant<membership_record_index, membership_prepare_failure>
membership_record_index::build(const map_effective_view& view, std::size_t byte_limit) {
    const auto capacity = membership_prepare_failure{membership_prepare_status::capacity_exceeded, {}};
    if (view.records.size() > byte_limit / sizeof(const topology_record*))
        return capacity;
    byte_limit -= view.records.size() * sizeof(const topology_record*);
    const auto max_entries = byte_limit / sizeof(space_indexed_record);
    std::size_t count = 0;
    for (const auto& read : view.reads) {
        if (read.status != surface_patch_status::present || read.payload == nullptr)
            continue;
        const auto size = read.payload->data().records.size();
        if (size > max_entries - count)
            return capacity;
        count += size;
    }
    membership_record_index index;
    index.by_reference_.reserve(count);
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
    const auto bound = index.bind(view);
    index.witness_order_.reserve(view.records.size());
    for (const auto& row : view.records)
        index.witness_order_.push_back(bound.record(row.reference).record);
    return index;
}

map_effective_view membership_record_index::bind(const map_effective_view& view) const noexcept {
    auto indexed = view;
    indexed.record_index = std::span<const space_indexed_record>{by_reference_};
    return indexed;
}

} // namespace khaoz::worlddata::map
