#include "membership_record_index.hpp"

#include "membership_byte_sizes.hpp"

#include <algorithm>
#include <numeric>

namespace khaoz::worlddata::map {

static_assert(sizeof(space_indexed_record) <= membership_byte_sizes::indexed_record);

namespace {

std::optional<std::size_t> reserve_record_index(const map_effective_view& view, std::size_t& bytes,
                                                membership_byte_refusal* refusal) noexcept {
    constexpr auto witness_bytes = membership_byte_sizes::rank + membership_byte_sizes::rank;
    if (!reserve_membership_bytes(view.records.size(), witness_bytes, bytes, refusal))
        return std::nullopt;
    std::size_t patch_records = 0;
    for (const auto& read : view.reads) {
        if (read.status != surface_patch_status::present || read.payload == nullptr)
            continue;
        const auto records = read.payload->data().records;
        const auto size = read.aside ? static_cast<std::size_t>(std::ranges::count_if(
                                           records, [&](const auto& row) { return view.holds(read, row.id); }))
                                     : records.size();
        if (!reserve_membership_bytes(size, membership_byte_sizes::indexed_record, bytes, refusal))
            return std::nullopt;
        patch_records += size;
    }
    return patch_records;
}

} // namespace

std::optional<std::size_t> membership_record_index::measure_bytes(const map_effective_view& view,
                                                                  std::size_t byte_limit) noexcept {
    auto remaining = byte_limit;
    if (!reserve_record_index(view, remaining, nullptr) ||
        !reserve_membership_bytes(view.surfaces.size(), membership_byte_sizes::rank, remaining))
        return std::nullopt;
    return byte_limit - remaining;
}

std::variant<membership_record_index, membership_prepare_failure>
membership_record_index::build(const map_effective_view& view, std::size_t byte_limit) {
    auto index = build_records(view, byte_limit);
    if (auto* records = std::get_if<membership_record_index>(&index);
        records != nullptr && !records->add_surfaces(view, byte_limit))
        return membership_prepare_failure{membership_prepare_status::capacity_exceeded, {}};
    return index;
}

bool membership_record_index::add_surfaces(const map_effective_view& view, std::size_t& bytes,
                                           membership_byte_refusal* refusal) {
    if (!reserve_membership_bytes(view.surfaces.size(), membership_byte_sizes::rank, bytes, refusal))
        return false;
    surfaces_by_id_ = order_surfaces(view);
    return true;
}

std::variant<membership_record_index, membership_prepare_failure>
membership_record_index::build_records(const map_effective_view& view, std::size_t& bytes,
                                       membership_byte_refusal* refusal) {
    membership_prepare_failure capacity{membership_prepare_status::capacity_exceeded, {}};
    const auto patch_records = reserve_record_index(view, bytes, refusal);
    if (!patch_records)
        return capacity;
    membership_record_index index;
    index.by_reference_.reserve(*patch_records);
    for (const auto& read : view.reads) {
        if (read.status != surface_patch_status::present || read.payload == nullptr)
            continue;
        const auto start = index.by_reference_.size();
        for (const auto& record : read.payload->data().records)
            if (view.holds(read, record.id))
                index.by_reference_.push_back({read.key, &record});
        std::ranges::sort(std::span{index.by_reference_}.subspan(start), [](const auto& a, const auto& b) {
            const auto order = ordinal_compare(a.record->id, b.record->id);
            return order != 0 ? order < 0 : a.record < b.record;
        });
    }
    index.witness_by_id_.resize(view.records.size());
    std::iota(index.witness_by_id_.begin(), index.witness_by_id_.end(), std::size_t{0});
    std::ranges::sort(index.witness_by_id_, {}, [&](auto i) { return std::pair{view.records[i].reference.id, i}; });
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
