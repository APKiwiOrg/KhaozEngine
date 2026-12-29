#include "water_domain.hpp"

#include "paint_clip.hpp"
#include "water_bounds_sweep.hpp"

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
    std::pmr::vector<water_geometry::bounds> boxes(&scratch);
    boxes.reserve(pieces.size());
    for (const auto* piece : pieces)
        boxes.push_back({wide_xz::from(piece->extent().minimum), wide_xz::from(piece->extent().maximum)});
    return visit_water_bound_pairs(boxes, pairs, scratch, [&](std::size_t first, std::size_t second) {
        return first < boundary && second >= boundary &&
               intersect_parts(scope, *pieces[first], *pieces[second], pairs, scratch);
    });
}

} // namespace khaoz::worlddata::map
