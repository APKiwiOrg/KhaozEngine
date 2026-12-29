#include "roof_intent_index.hpp"

#include "membership_byte_sizes.hpp"
#include "membership_demands.hpp"

#include <algorithm>
#include <limits>
#include <numeric>

namespace khaoz::worlddata::map {

roof_intent_index::roof_intent_index(roof_intent_view source) : source_(source), roofs_(source.roofs.size()) {
    std::iota(roofs_.begin(), roofs_.end(), std::size_t{0});
    const auto roof_id = [source](std::size_t i) { return source.roofs[i].id; };
    std::ranges::sort(roofs_, {}, roof_id);
    unique_ = std::ranges::adjacent_find(roofs_, {}, roof_id) == roofs_.end();

    groups_.reserve(source.groups.size());
    for (std::size_t i = 0; i < source.groups.size(); ++i)
        groups_.push_back({source.groups[i].id, i, source.groups[i].rooms.size()});
    std::ranges::sort(groups_, {}, &group_row::id);
    std::size_t distinct = 0;
    for (const auto row : groups_) {
        if (distinct != 0 && groups_[distinct - 1].id == row.id) {
            unique_ = false;
            auto& rooms = groups_[distinct - 1].rooms;
            rooms += std::min(row.rooms, std::numeric_limits<std::uint64_t>::max() - rooms);
        } else {
            groups_[distinct++] = row;
        }
    }
    groups_.resize(distinct);
}

std::size_t roof_intent_index::roof(std::string_view id) const noexcept {
    const auto at = std::ranges::lower_bound(roofs_, id, {}, [this](std::size_t i) { return source_.roofs[i].id; });
    return at == roofs_.end() || source_.roofs[*at].id != id ? missing : *at;
}

const roof_intent_index::group_row* roof_intent_index::find_group(std::string_view id) const noexcept {
    const auto at = std::ranges::lower_bound(groups_, id, {}, &group_row::id);
    return at == groups_.end() || at->id != id ? nullptr : &*at;
}

std::size_t roof_intent_index::group(std::string_view id) const noexcept {
    const auto* found = find_group(id);
    return found == nullptr ? missing : found->authored;
}

std::uint64_t roof_intent_index::expanded_rooms(std::string_view id) const noexcept {
    const auto* found = find_group(id);
    return found == nullptr ? 0 : found->rooms;
}

bool roof_intent_index::references_exist(const prefab_roof_link& link) const noexcept {
    return roof(link.roof.id) != missing &&
           std::ranges::all_of(link.groups, [this](const auto& reference) { return group(reference.id) != missing; });
}

membership_prepare_status roof_intent_index::preflight() const noexcept {
    using enum membership_prepare_status;
    if (!unique())
        return invalid;
    for (const auto& link : source_.links) {
        exact_value threshold;
        if (exact_value::from_single(link.above_y, threshold) != exact_status::ok)
            return not_representable;
        if (!references_exist(link))
            return invalid;
    }
    return complete;
}

bool roof_intent_index::reserve_bytes(roof_intent_view source, std::size_t& bytes,
                                      membership_byte_refusal& refusal) noexcept {
    static_assert(sizeof(group_row) <= membership_byte_sizes::roof_group);
    return reserve_membership_bytes(source.roofs.size(), membership_byte_sizes::rank, bytes, &refusal) &&
           reserve_membership_bytes(source.groups.size(), membership_byte_sizes::roof_group, bytes, &refusal);
}

} // namespace khaoz::worlddata::map
