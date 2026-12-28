#include "water_domain.hpp"

#include "bounds_stab_index.hpp"
#include "paint_clip.hpp"

#include <algorithm>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <memory_resource>
#include <set>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

bool overlaps(const membership_rect& a, const membership_rect& b) {
    return a.minimum.x < b.maximum.x && b.minimum.x < a.maximum.x && a.minimum.z < b.maximum.z &&
           b.minimum.z < a.maximum.z;
}

enum class edge_state : std::uint8_t { queued, active, retired };

template <typename Visit>
bool sweep(std::span<water_domain_piece* const> pieces, water_pair_budget& pairs, std::pmr::memory_resource& memory,
           Visit visit) {
    const auto count = pieces.size();
    std::pmr::vector<exact_value> coordinates(&memory);
    coordinates.reserve(2 * count);
    std::pmr::vector<std::size_t> entries(count, &memory), exits(count, &memory);
    for (std::size_t index = 0; index < count; ++index) {
        const auto& extent = pieces[index]->extent();
        coordinates.push_back(extent.minimum.z);
        coordinates.push_back(extent.maximum.z);
        entries[index] = exits[index] = index;
    }
    std::ranges::sort(coordinates);
    coordinates.erase(std::unique(coordinates.begin(), coordinates.end()), coordinates.end());
    std::ranges::sort(entries, [&](auto a, auto b) {
        return std::pair{pieces[a]->extent().minimum.x, a} < std::pair{pieces[b]->extent().minimum.x, b};
    });
    std::ranges::sort(exits, [&](auto a, auto b) {
        return std::pair{pieces[a]->extent().maximum.x, a} < std::pair{pieces[b]->extent().maximum.x, b};
    });

    const auto width = std::bit_ceil(coordinates.size());
    std::size_t places = 0;
    std::pmr::vector<edge_span> spans(&memory);
    spans.reserve(count);
    for (const auto* piece : pieces) {
        const auto& box = piece->extent();
        const auto low =
            static_cast<std::size_t>(std::ranges::lower_bound(coordinates, box.minimum.z) - coordinates.begin());
        const auto high =
            static_cast<std::size_t>(std::ranges::lower_bound(coordinates, box.maximum.z) - coordinates.begin());
        spans.push_back(ring_stab_index::layout(width, low, high, places));
    }

    ring_stab_index stabs(coordinates.size(), memory, places);
    std::pmr::set<std::pair<std::size_t, std::size_t>> by_low(&memory);
    std::pmr::vector<edge_state> state(count, edge_state::queued, &memory);
    std::size_t next_exit = 0;
    for (const auto current : entries) {
        const auto& box = pieces[current]->extent();
        while (next_exit < count && pieces[exits[next_exit]]->extent().maximum.x <= box.minimum.x) {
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
            return !candidate || !overlaps(box, pieces[other]->extent()) ||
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

bool intersect_parts(const fp::FpScope& scope, water_domain_piece& first, water_domain_piece& second,
                     water_pair_budget& pairs, std::pmr::memory_resource& memory) {
    const auto a = first.convex_parts(scope, pairs);
    const auto b = second.convex_parts(scope, pairs);
    paint::arithmetic math(memory);
    for (const auto& left : a) {
        for (const auto& right : b) {
            pairs.charge(1);
            if (!paint::overlaps(math, {left.extent.minimum, left.extent.maximum},
                                 {right.extent.minimum, right.extent.maximum}))
                continue;
            pairs.charge(static_cast<std::uint64_t>(left.ring.size()) * right.ring.size());
            water_exact_storage storage(memory);
            const auto clipped = water_geometry::clip_convex(storage, {left.ring, right.ring});
            if (water_geometry::signed_area(storage, clipped).sign() > 0)
                return true;
        }
    }
    return false;
}

} // namespace

bool water_domains_overlap(const fp::FpScope& scope, water_domain_pair domains, water_pair_budget& pairs,
                           std::pmr::memory_resource& scratch) {
    if (!overlaps(domains.first.extent, domains.second.extent))
        return false;
    const auto boundary = domains.first.pieces.size();
    std::pmr::vector<water_domain_piece*> pieces(&scratch);
    pieces.reserve(boundary + domains.second.pieces.size());
    for (auto& piece : domains.first.pieces)
        pieces.push_back(&piece);
    for (auto& piece : domains.second.pieces)
        pieces.push_back(&piece);
    return sweep(pieces, pairs, scratch, [&](std::size_t first, std::size_t second) {
        return first < boundary && second >= boundary &&
               intersect_parts(scope, *pieces[first], *pieces[second], pairs, scratch);
    });
}

} // namespace khaoz::worlddata::map
