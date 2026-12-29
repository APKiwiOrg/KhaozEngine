#include "water_column.hpp"

#include <iterator>
#include <map>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using intervals = std::map<exact_value, membership_occupied_part>;

bool before(const std::optional<exact_value>& upper, exact_value lower) { return upper && *upper <= lower; }

auto first_possible(auto& parts, exact_value lower) {
    auto start = parts.upper_bound(lower);
    if (start != parts.begin()) {
        auto earlier = std::prev(start);
        if (!before(earlier->second.upper, lower))
            return earlier;
    }
    return start;
}

template <typename Emit> bool subtract_bands(const membership_occupied_part& raw, const intervals& bands, Emit emit) {
    auto cursor = raw.lower;
    auto floor = raw.floor;
    for (auto row = first_possible(bands, cursor); row != bands.end(); ++row) {
        const auto& band = row->second;
        if (before(raw.upper, band.lower))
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
    if (before(raw.upper, cursor))
        return true;
    auto part = raw;
    part.lower = cursor;
    part.floor = floor;
    return emit(std::move(part));
}

bool add_occupied(intervals& occupied, membership_occupied_part part) {
    auto row = first_possible(occupied, part.lower);
    while (row != occupied.end() && !before(part.upper, row->first)) {
        const auto& other = row->second;
        if (other.owner != part.owner)
            return false;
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
    occupied.emplace_hint(row, lower, std::move(part));
    return true;
}

} // namespace

std::optional<std::vector<membership_occupied_part>> water_column_parts(std::span<const membership_occupied_part> raw) {
    intervals bands;
    intervals occupied;
    for (const auto& row : raw) {
        if (!row.portal)
            continue;
        subtract_bands(row, bands, [&](membership_occupied_part cut) {
            const auto lower = cut.lower;
            bands.emplace(lower, std::move(cut));
            return true;
        });
    }
    for (const auto& row : raw)
        if (!row.portal && !subtract_bands(row, bands, [&](membership_occupied_part cut) {
                return add_occupied(occupied, std::move(cut));
            }))
            return std::nullopt;

    std::vector<membership_occupied_part> result;
    result.reserve(bands.size() + occupied.size());
    auto band = bands.begin();
    auto owner = occupied.begin();
    while (band != bands.end() || owner != occupied.end()) {
        if (owner == occupied.end() || (band != bands.end() && band->first <= owner->first))
            result.push_back(std::move((band++)->second));
        else
            result.push_back(std::move((owner++)->second));
    }
    return result;
}

} // namespace khaoz::worlddata::map
