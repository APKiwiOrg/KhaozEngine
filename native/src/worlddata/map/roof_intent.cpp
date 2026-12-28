#include "roof_intent.hpp"

#include "membership_observer.hpp"

#include <algorithm>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

template <typename Row> bool duplicate_ids(std::span<const Row> rows) noexcept {
    for (std::size_t i = 0; i < rows.size(); ++i)
        if (std::ranges::find(rows.first(i), rows[i].id, &Row::id) != rows.first(i).end())
            return true;
    return false;
}

void conceal(roof_intent_row& row) noexcept {
    row.colour_visible = false;
    row.camera_boom_blocks = false;
}

} // namespace

void require_roof_mode(roof_mode mode) {
    switch (mode) {
    case roof_mode::automatic:
    case roof_mode::always_visible:
    case roof_mode::always_hidden:
        return;
    }
    throw std::invalid_argument("invalid roof mode");
}

membership_prepare_status roof_intent::preflight(roof_intent_view source) noexcept {
    if (duplicate_ids(source.roofs) || duplicate_ids(source.groups))
        return membership_prepare_status::invalid;
    for (const auto& link : source.links) {
        exact_value threshold;
        if (exact_value::from_single(link.above_y, threshold) != exact_status::ok)
            return membership_prepare_status::not_representable;
        if (std::ranges::find(source.roofs, link.roof.id, &prefab_reference::id) == source.roofs.end())
            return membership_prepare_status::invalid;
        for (const auto& group : link.groups)
            if (std::ranges::find(source.groups, group.id, &prefab_roof_group::id) == source.groups.end())
                return membership_prepare_status::invalid;
    }
    return membership_prepare_status::complete;
}

roof_intent::roof_intent(roof_intent_view source) {
    if (duplicate_ids(source.roofs) || duplicate_ids(source.groups))
        throw std::invalid_argument("duplicate roof inventory id");
    rows_.reserve(source.roofs.size());
    for (const auto& roof : source.roofs)
        rows_.push_back({roof.id});
    for (const auto& link : source.links) {
        const auto roof = std::ranges::find(source.roofs, link.roof.id, &prefab_reference::id);
        if (roof == source.roofs.end())
            throw std::out_of_range("missing roof placement");
        const auto index = static_cast<std::size_t>(roof - source.roofs.begin());
        const auto first = links_.size();
        for (const auto& room : link.rooms)
            links_.push_back({room.id, index, {}});
        for (const auto& reference : link.groups) {
            const auto group = std::ranges::find(source.groups, reference.id, &prefab_roof_group::id);
            if (group == source.groups.end())
                throw std::out_of_range("missing roof group");
            for (const auto& room : group->rooms)
                links_.push_back({room.id, index, {}});
        }
        exact_value threshold;
        if (exact_value::from_single(link.above_y, threshold) != exact_status::ok)
            throw std::overflow_error("roof link threshold is not representable");
        for (auto& room : std::span{links_}.subspan(first))
            room.above_y = threshold;
    }
    std::ranges::sort(links_, [](const room_link& a, const room_link& b) {
        if (a.room != b.room)
            return a.room < b.room;
        if (a.roof != b.roof)
            return a.roof < b.roof;
        return a.above_y > b.above_y;
    });
    const auto duplicates = std::ranges::unique(
        links_, [](const room_link& a, const room_link& b) { return a.room == b.room && a.roof == b.roof; });
    links_.erase(duplicates.begin(), duplicates.end());
}

void roof_intent::evaluate(const membership_observation& observation, roof_mode mode,
                           std::span<roof_intent_row> rows) const {
    if (rows.size() != rows_.size())
        throw std::invalid_argument("roof output size differs from inventory");
    std::ranges::copy(rows_, rows.begin());
    if (mode == roof_mode::always_hidden) {
        for (auto& row : rows)
            conceal(row);
        return;
    }
    if (mode != roof_mode::automatic || observation.status != membership_status::resolved || !observation.space)
        return;
    const auto room = *observation.space;
    auto link = std::ranges::lower_bound(links_, room, {}, &room_link::room);
    for (; link != links_.end() && link->room == room; ++link)
        if (observation.point.y < link->above_y)
            conceal(rows[link->roof]);
}

} // namespace khaoz::worlddata::map
