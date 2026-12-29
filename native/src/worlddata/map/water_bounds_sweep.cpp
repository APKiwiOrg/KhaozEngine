#include "water_bounds_sweep.hpp"

#include "bounds_stab_index.hpp"
#include "paint_clip.hpp"

#include <algorithm>
#include <bit>
#include <cstdint>
#include <set>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

bool overlaps(paint::arithmetic& math, const water_geometry::bounds& a, const water_geometry::bounds& b) {
    return paint::overlaps(math, {a.minimum, a.maximum}, {b.minimum, b.maximum});
}

enum class edge_state : std::uint8_t { queued, active, retired };

} // namespace

bool visit_water_bound_pairs(std::span<const water_geometry::bounds> pieces, water_pair_budget& pairs,
                             std::pmr::memory_resource& memory, const water_bound_pair_visitor& visit) {
    const auto count = pieces.size();
    if (count < 2)
        return false;
    paint::arithmetic math(memory);
    const auto less = [&](const wide_rational& a, const wide_rational& b) { return math.compare(a, b) < 0; };
    std::pmr::vector<wide_rational> coordinates(&memory);
    coordinates.reserve(2 * count);
    std::pmr::vector<std::size_t> entries(count, &memory), exits(count, &memory);
    for (std::size_t index = 0; index < count; ++index) {
        const auto& extent = pieces[index];
        coordinates.push_back(extent.minimum.z);
        coordinates.push_back(extent.maximum.z);
        entries[index] = exits[index] = index;
    }
    std::ranges::sort(coordinates, less);
    coordinates.erase(std::unique(coordinates.begin(), coordinates.end()), coordinates.end());
    std::ranges::sort(entries, [&](auto a, auto b) {
        const auto order = math.compare(pieces[a].minimum.x, pieces[b].minimum.x);
        return order == 0 ? a < b : order < 0;
    });
    std::ranges::sort(exits, [&](auto a, auto b) {
        const auto order = math.compare(pieces[a].maximum.x, pieces[b].maximum.x);
        return order == 0 ? a < b : order < 0;
    });

    const auto width = std::bit_ceil(coordinates.size());
    std::size_t places = 0;
    std::pmr::vector<edge_span> spans(&memory);
    spans.reserve(count);
    for (const auto& box : pieces) {
        const auto low =
            static_cast<std::size_t>(std::ranges::lower_bound(coordinates, box.minimum.z, less) - coordinates.begin());
        const auto high =
            static_cast<std::size_t>(std::ranges::lower_bound(coordinates, box.maximum.z, less) - coordinates.begin());
        spans.push_back(ring_stab_index::layout(width, {low, high, 0}, places));
    }

    ring_stab_index stabs(coordinates.size(), memory, places);
    std::pmr::set<std::pair<std::size_t, std::size_t>> by_low(&memory);
    std::pmr::vector<edge_state> state(count, edge_state::queued, &memory);
    std::size_t next_exit = 0;
    for (const auto current : entries) {
        const auto& box = pieces[current];
        while (next_exit < count && math.compare(pieces[exits[next_exit]].maximum.x, box.minimum.x) <= 0) {
            const auto retired = exits[next_exit++];
            if (state[retired] == edge_state::active) {
                by_low.erase({spans[retired].low, retired});
                stabs.remove(spans[retired], retired);
            }
            state[retired] = edge_state::retired;
        }

        const auto span = spans[current];
        const auto check = [&](std::size_t other, bool candidate) {
            pairs.charge(1);
            return !candidate || !overlaps(math, box, pieces[other]) ||
                   !visit(std::min(current, other), std::max(current, other));
        };
        for (auto entry = by_low.lower_bound({span.low, 0}); entry != by_low.end() && entry->first < span.high; ++entry)
            if (!check(entry->second, true))
                return true;
        if (!stabs.at(span.low, [&](std::size_t other) { return check(other, spans[other].low < span.low); }))
            return true;
        if (state[current] != edge_state::retired) {
            by_low.emplace(span.low, current);
            stabs.add(span, current);
            state[current] = edge_state::active;
        }
    }
    return false;
}

} // namespace khaoz::worlddata::map
