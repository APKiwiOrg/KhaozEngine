#include "membership_cold_input.hpp"

#include "map_text.hpp"
#include "membership_prism.hpp"

#include <algorithm>
#include <limits>
#include <new>

namespace khaoz::worlddata::map {
namespace {

membership_record_index acquire_records(const map_effective_view& view) {
    auto index = membership_record_index::build(view, std::numeric_limits<std::size_t>::max());
    if (!std::holds_alternative<membership_record_index>(index))
        throw std::bad_alloc{};
    return std::get<membership_record_index>(std::move(index));
}

} // namespace

membership_cold_view::membership_cold_view(const map_effective_view& view)
    : source_(view), records_(acquire_records(view)), indexed_(records_.bind(view)),
      spaces_(indexed_, records_.witness_order()), cache_(indexed_, records_.witness_order()) {
    const auto records = records_.witness_order();
    ordered_.reserve(records.size());
    for (const auto* record : records)
        if (record != nullptr)
            ordered_.push_back(record);
    std::ranges::sort(ordered_, ordinal_less{}, &topology_record::id);
    std::vector<std::size_t> room_counts(spaces_.spaces().size());
    for (const auto* record : ordered_) {
        if (const auto* footprint = std::get_if<space_footprint>(&record->value)) {
            footprints_.push_back(record);
            const auto s = spaces_.find(footprint->space.id);
            if (s != no_space && std::get<space_record>(spaces_[s].record->value).kind == space_kind::room)
                room_failure_ = membership_room_failure::footprint;
        } else if (std::holds_alternative<cave_portal>(record->value)) {
            portals_.push_back(record);
        } else if (const auto* prism = std::get_if<prism_domain>(&record->value)) {
            prisms_.push_back(record);
            prism_vertices_ += prism_vertex_count(prism->footprint);
            const auto s = spaces_.find(prism->space.id);
            if (s != no_space)
                ++room_counts[s];
        }
    }
    if (room_failure_ == membership_room_failure::none)
        for (std::size_t i = 0; i < room_counts.size(); ++i) {
            const auto& space = std::get<space_record>(spaces_[i].record->value);
            if (space.kind == space_kind::room && !space.alias_of && room_counts[i] != 1) {
                room_failure_ = membership_room_failure::prism_count;
                break;
            }
        }
}

std::size_t membership_cold_view::part_limit() const noexcept {
    constexpr auto limit = 64 * 1024 * 1024 / membership_point_work::bytes_per_part();
    if (footprints_.size() > limit / (prisms_.size() + 1))
        return 0;
    auto parts = std::max(std::size_t{1}, footprints_.size() * (prisms_.size() + 1));
    for (std::size_t i = 0; i < prisms_.size(); ++i) {
        const auto& prism = std::get<prism_domain>(prisms_[i]->value);
        const auto space = spaces_.anchored(indexed_, prism.space);
        if (space == no_space || spaces_[space].owner == no_space)
            continue;
        const auto owner = spaces_[space].owner;
        std::size_t paths = 1;
        for (std::size_t j = 0; j < prisms_.size(); ++j) {
            if (i == j)
                continue;
            const auto other = spaces_.anchored(indexed_, std::get<prism_domain>(prisms_[j]->value).space);
            if (other == no_space || spaces_[other].owner != owner)
                continue;
            if (j < i) {
                paths = 1;
                break;
            }
            ++paths;
        }
        if (parts > limit / paths)
            return 0;
        parts *= paths;
    }
    return parts;
}

} // namespace khaoz::worlddata::map
