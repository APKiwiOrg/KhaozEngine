#include "roof_intent.hpp"

#include "map_text.hpp"
#include "membership_byte_sizes.hpp"
#include "membership_observer.hpp"
#include "roof_intent_index.hpp"

#include <algorithm>
#include <numeric>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

void conceal(roof_intent_row& row) noexcept {
    row.colour_visible = false;
    row.camera_boom_blocks = false;
}

std::optional<std::string_view> automatic_room(const membership_observation& observation, roof_mode mode) noexcept {
    return mode == roof_mode::automatic && observation.status == membership_status::resolved ? observation.space
                                                                                             : std::nullopt;
}

bool reference_less(const prefab_reference& a, const prefab_reference& b) noexcept {
    if (const auto scope = ordinal_compare(a.scope, b.scope); scope != 0)
        return scope < 0;
    if (const auto kind = ordinal_compare(a.kind, b.kind); kind != 0)
        return kind < 0;
    return ordinal_compare(a.id, b.id) < 0;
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

bool roof_intent::build(roof_intent_view source, const roof_intent_index& index, std::size_t& bytes,
                        membership_byte_refusal& refusal) {
    static_assert(sizeof(roof_intent_row) <= membership_byte_sizes::roof_row);
    static_assert(sizeof(intent_link) <= membership_byte_sizes::roof_link);
    static_assert(sizeof(room_edge) <= membership_byte_sizes::room_edge);
    static_assert(sizeof(group_edge) <= membership_byte_sizes::group_edge);
    if (!reserve_membership_bytes(source.roofs.size(), membership_byte_sizes::roof_row, bytes, &refusal) ||
        !reserve_membership_bytes(source.links.size(), membership_byte_sizes::roof_link, bytes, &refusal))
        return false;
    auto available = bytes;
    std::size_t room_groups = 0, room_links = 0, group_links = 0;
    for (const auto& group : source.groups) {
        if (!reserve_membership_bytes(group.rooms.size(), membership_byte_sizes::room_edge, available, &refusal))
            return false;
        room_groups += group.rooms.size();
    }
    for (const auto& link : source.links) {
        const auto groups = static_cast<std::size_t>(
            std::ranges::count_if(link.groups, [&](const auto& group) { return index.expanded_rooms(group.id) != 0; }));
        if (!reserve_membership_bytes(link.rooms.size(), membership_byte_sizes::room_edge, available, &refusal) ||
            !reserve_membership_bytes(groups, membership_byte_sizes::group_edge, available, &refusal))
            return false;
        room_links += link.rooms.size();
        group_links += groups;
    }
    bytes = available;
    rows_.reserve(source.roofs.size());
    links_.reserve(source.links.size());
    room_groups_.reserve(room_groups);
    direct_.reserve(room_links);
    group_links_.reserve(group_links);
    for (const auto& roof : source.roofs)
        rows_.push_back({roof.id});
    for (std::size_t group = 0; group < source.groups.size(); ++group)
        for (const auto& room : source.groups[group].rooms)
            room_groups_.emplace_back(room.id, group);
    for (const auto& link : source.links) {
        exact_value threshold;
        exact_value::from_single(link.above_y, threshold);
        const auto id = links_.size();
        links_.push_back({index.roof(link.roof.id), threshold});
        for (const auto& room : link.rooms)
            direct_.emplace_back(room.id, id);
        for (const auto& group : link.groups)
            if (index.expanded_rooms(group.id) != 0)
                group_links_.emplace_back(index.group(group.id), id);
    }
    const auto compact = [](auto& edges) {
        std::ranges::sort(edges);
        const auto duplicates = std::ranges::unique(edges);
        edges.erase(duplicates.begin(), duplicates.end());
    };
    compact(room_groups_);
    compact(direct_);
    compact(group_links_);
    return true;
}

void roof_intent::evaluate(const membership_observation& observation, roof_mode mode,
                           std::span<roof_intent_row> rows) const {
    if (rows.size() != rows_.size())
        throw std::invalid_argument("roof output size differs from inventory");
    std::ranges::copy(rows_, rows.begin());
    if (mode == roof_mode::always_hidden) {
        std::ranges::for_each(rows, conceal);
        return;
    }
    const auto room = automatic_room(observation, mode);
    if (!room)
        return;
    const auto check_link = [&](std::size_t linked) {
        const auto& link = links_[linked];
        auto& row = rows[link.roof];
        if (row.colour_visible && observation.point.y < link.above_y)
            conceal(row);
    };
    for (const auto& [key, linked] : std::ranges::equal_range(direct_, *room, {}, &room_edge::first))
        check_link(linked);
    for (const auto& [key, group] : std::ranges::equal_range(room_groups_, *room, {}, &room_edge::first))
        for (const auto& [matched, linked] : std::ranges::equal_range(group_links_, group, {}, &group_edge::first))
            check_link(linked);
}

std::vector<roof_intent_row> evaluate_cold_roof_intent(roof_intent_view source,
                                                       const membership_observation& observation, roof_mode mode) {
    const roof_intent_index index(source);
    if (!index.unique())
        throw std::invalid_argument("duplicate roof inventory id");
    std::vector<std::size_t> order(source.roofs.size());
    std::iota(order.begin(), order.end(), std::size_t{0});
    std::ranges::sort(order, reference_less, [source](std::size_t i) { return source.roofs[i]; });
    std::vector<roof_intent_row> rows;
    rows.reserve(order.size());
    std::vector<std::size_t> output_rank(order.size());
    for (const auto authored : order) {
        output_rank[authored] = rows.size();
        rows.push_back({source.roofs[authored].id});
    }
    order.resize(source.links.size());
    std::iota(order.begin(), order.end(), std::size_t{0});
    std::ranges::sort(order, [source](std::size_t a, std::size_t b) {
        const auto by_id = ordinal_compare(source.links[a].id, source.links[b].id);
        return by_id == 0 ? a < b : by_id < 0;
    });
    const auto room = automatic_room(observation, mode);
    std::vector<std::uint8_t> group_matches(source.groups.size());
    if (room)
        for (std::size_t i = 0; i < source.groups.size(); ++i) {
            const auto rooms = source.groups[i].rooms;
            group_matches[i] = std::ranges::find(rooms, *room, &prefab_reference::id) != rooms.end();
        }
    for (const auto authored : order) {
        const auto& link = source.links[authored];
        const auto roof = index.roof(link.roof.id);
        if (roof == roof_intent_index::missing)
            throw std::out_of_range("missing roof placement");
        bool matches = room && std::ranges::find(link.rooms, *room, &prefab_reference::id) != link.rooms.end();
        for (const auto& reference : link.groups) {
            const auto group = index.group(reference.id);
            if (group == roof_intent_index::missing)
                throw std::out_of_range("missing roof group");
            matches |= group_matches[group] != 0;
        }
        exact_value threshold;
        const auto status = exact_value::from_single(link.above_y, threshold);
        if (status == exact_status::not_finite)
            throw std::invalid_argument("nonfinite roof link threshold");
        if (status != exact_status::ok)
            throw std::overflow_error("roof link threshold is not representable");
        if (matches && observation.point.y < threshold)
            conceal(rows[output_rank[roof]]);
    }
    if (mode == roof_mode::always_hidden)
        std::ranges::for_each(rows, conceal);
    return rows;
}

} // namespace khaoz::worlddata::map
