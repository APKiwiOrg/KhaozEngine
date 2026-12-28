#include "membership_cold_input.hpp"

#include "filled.hpp"
#include "map_text.hpp"
#include "membership_prism.hpp"

#include <algorithm>
#include <limits>
#include <new>
#include <tuple>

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
    for (const auto& surface : indexed_.surfaces)
        if (surface.indoor)
            indoor_.push_back(&surface);
    std::ranges::sort(indoor_, ordinal_less{}, [](const effective_surface* surface) { return surface->ground.id; });
    for (std::size_t i = 0; i < indoor_.size(); ++i)
        if (const auto space = spaces_.find(filled(indoor_[i]->indoor).parent_space.id); space != no_space)
            indoor_spaces_.push_back({space, i});
    std::ranges::sort(indoor_spaces_, {}, [](const indoor_space& row) { return std::tie(row.space, row.rank); });
    const auto records = records_.witness_order();
    if (std::ranges::any_of(
            records, [](const auto* row) { return row != nullptr && std::holds_alternative<cave_portal>(row->value); }))
        portal_prisms_.build(records);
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

} // namespace khaoz::worlddata::map
