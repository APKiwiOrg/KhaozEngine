#include "membership_record_index.hpp"

#include "membership_byte_sizes.hpp"

#include <algorithm>
#include <numeric>

namespace khaoz::worlddata::map {

static_assert(sizeof(space_indexed_record) <= membership_byte_sizes::indexed_record);

std::optional<membership_index_storage> membership_record_index::measure(const map_effective_view& view,
                                                                         std::size_t bytes,
                                                                         membership_byte_refusal* refusal) noexcept {
    auto remaining = bytes;
    constexpr auto witness_bytes = membership_byte_sizes::rank + membership_byte_sizes::rank;
    if (!reserve_membership_bytes(view.records.size(), witness_bytes, remaining, refusal) ||
        !reserve_membership_bytes(view.surfaces.size(), membership_byte_sizes::rank, remaining, refusal))
        return std::nullopt;
    std::size_t count = 0;
    for (const auto& read : view.reads) {
        if (read.status != surface_patch_status::present || read.payload == nullptr)
            continue;
        const auto size = read.payload->data().records.size();
        if (!reserve_membership_bytes(size, membership_byte_sizes::indexed_record, remaining, refusal))
            return std::nullopt;
        count += size;
    }
    return membership_index_storage{bytes - remaining, count};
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
    index.surfaces_by_id_ = order_surfaces(view);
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
