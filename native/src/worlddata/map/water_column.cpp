#include "water_column.hpp"

#include "map_text.hpp"

#include <iterator>
#include <map>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

struct ranked_interval {
    membership_occupied_part part;
    std::size_t rank;
};

using intervals = std::map<exact_value, ranked_interval>;

bool before(const membership_occupied_part& part, exact_value lower) { return part.upper && *part.upper <= lower; }

auto first_possible(auto& parts, exact_value lower) {
    auto start = parts.upper_bound(lower);
    if (start != parts.begin()) {
        auto earlier = std::prev(start);
        if (!before(earlier->second.part, lower))
            return earlier;
    }
    return start;
}

template <typename Emit> bool subtract_bands(const membership_occupied_part& raw, const intervals& bands, Emit emit) {
    auto cursor = raw.lower;
    auto floor = raw.floor;
    for (auto row = first_possible(bands, cursor); row != bands.end(); ++row) {
        const auto& band = row->second.part;
        if (before(raw, band.lower))
            break;
        if (cursor < band.lower) {
            auto part = raw;
            part.lower = cursor;
            part.floor = floor;
            part.upper = band.lower;
            part.ceiling = band.floor;
            if (!emit(std::move(part)))
                return false;
        }
        if (!band.upper)
            return true;
        cursor = *band.upper;
        floor = band.ceiling;
    }
    if (before(raw, cursor))
        return true;
    auto part = raw;
    part.lower = cursor;
    part.floor = floor;
    return emit(std::move(part));
}

bool add_occupied(intervals& occupied, membership_occupied_part part, std::size_t rank, water_column_overlap& overlap) {
    auto row = first_possible(occupied, part.lower);
    auto end = row;
    const ranked_interval* first = nullptr;
    for (; end != occupied.end() && !before(part, end->first); ++end) {
        const auto& other = end->second;
        if (other.part.owner != part.owner && (!first || other.rank < first->rank))
            first = &other;
    }
    if (first) {
        overlap.owners = {first->part.owner, part.owner};
        if (ordinal_compare(overlap.owners[0], overlap.owners[1]) > 0)
            std::swap(overlap.owners[0], overlap.owners[1]);
        return false;
    }
    while (row != end) {
        const auto& other = row->second.part;
        const bool other_tops = part.upper && (!other.upper || *part.upper < *other.upper);
        const auto upper = other_tops ? other.upper : part.upper;
        const auto ceiling = other_tops ? other.ceiling : part.ceiling;
        if (other.lower < part.lower)
            part = other;
        part.upper = upper;
        part.ceiling = ceiling;
        row = occupied.erase(row);
    }
    const auto lower = part.lower;
    occupied.emplace_hint(end, lower, ranked_interval{std::move(part), rank});
    return true;
}

} // namespace

water_column_result water_column_parts(std::span<const membership_occupied_part> raw) {
    intervals bands;
    intervals occupied;
    for (const auto& row : raw) {
        if (!row.portal)
            continue;
        subtract_bands(row, bands, [&](membership_occupied_part cut) {
            const auto lower = cut.lower;
            bands.emplace(lower, ranked_interval{std::move(cut), 0});
            return true;
        });
    }
    water_column_overlap overlap{};
    std::size_t rank = 0;
    for (const auto& row : raw)
        if (!row.portal && !subtract_bands(row, bands, [&](membership_occupied_part cut) {
                return add_occupied(occupied, std::move(cut), rank++, overlap);
            }))
            return overlap;

    std::vector<membership_occupied_part> result;
    result.reserve(bands.size() + occupied.size());
    auto band = bands.begin();
    auto owner = occupied.begin();
    while (band != bands.end() || owner != occupied.end()) {
        if (owner == occupied.end() || (band != bands.end() && band->first <= owner->first))
            result.push_back(std::move((band++)->second.part));
        else
            result.push_back(std::move((owner++)->second.part));
    }
    return result;
}

} // namespace khaoz::worlddata::map
