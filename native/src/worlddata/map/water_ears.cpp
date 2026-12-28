#include "water_ears.hpp"

#include "exact_affine.hpp"

namespace khaoz::worlddata::map {
namespace {

struct ring_link {
    std::size_t previous;
    std::size_t next;
};

int turn(const fp::FpScope& scope, std::span<const exact_xz> ring, const water_ear& indices) noexcept {
    return exact_affine::orientation(scope, ring[indices[0]], ring[indices[1]], ring[indices[2]]).sign;
}

bool is_ear(const fp::FpScope& scope, std::span<const exact_xz> ring, std::span<const ring_link> links,
            const water_ear& indices) noexcept {
    const auto [before, vertex, after] = indices;
    for (auto point = links[after].next; point != before; point = links[point].next) {
        if (turn(scope, ring, {before, vertex, point}) >= 0 && turn(scope, ring, {vertex, after, point}) >= 0 &&
            turn(scope, ring, {after, before, point}) >= 0)
            return false;
    }
    return true;
}

} // namespace

std::optional<std::vector<water_ear>> water_ears(const fp::FpScope& scope, std::span<const exact_xz> corners,
                                                 water_pair_budget& budget) {
    if (corners.size() < 3)
        return std::nullopt;
    std::vector<ring_link> links;
    links.reserve(corners.size());
    for (std::size_t i = 0; i < corners.size(); ++i)
        links.push_back({i == 0 ? corners.size() - 1 : i - 1, (i + 1) % corners.size()});

    std::vector<water_ear> triangles;
    std::size_t current = 0;
    std::size_t first = 0;
    std::size_t remaining = corners.size();
    std::size_t since_clip = 0;
    while (remaining > 3) {
        budget.charge(remaining);
        const auto [before, after] = links[current];
        const water_ear ear{before, current, after};
        const auto winding = turn(scope, corners, ear);
        if (winding == 0 || (winding > 0 && is_ear(scope, corners, links, ear))) {
            if (winding > 0)
                triangles.push_back(ear);
            links[before].next = after;
            links[after].previous = before;
            if (current == first)
                first = after;
            --remaining;
            since_clip = 0;
        } else if (++since_clip > remaining) {
            return std::nullopt;
        }
        current = after;
    }
    const water_ear last{first, links[first].next, links[first].previous};
    if (turn(scope, corners, last) > 0)
        triangles.push_back(last);
    return triangles;
}

} // namespace khaoz::worlddata::map
