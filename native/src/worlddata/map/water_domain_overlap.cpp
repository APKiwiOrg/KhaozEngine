#include "water_domain.hpp"

#include "paint_clip.hpp"
#include "water_bounds_sweep.hpp"
#include "water_footprint_overlap.hpp"

#include <algorithm>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <memory_resource>
#include <set>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

bool intersect_parts(const fp::FpScope& scope, water_domain_piece& first, water_domain_piece& second,
                     water_pair_budget& pairs, std::pmr::memory_resource& memory) {
    const auto a = first.convex_parts(scope, pairs);
    const auto b = second.convex_parts(scope, pairs);
    paint::arithmetic math(memory);
    for (const auto& left : a) {
        for (const auto& right : b) {
            pairs.charge(1);
            if (!water_geometry::overlaps(math, left.extent, right.extent))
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

water_geometry::bounds bounds_of(const water_domain_piece& piece) noexcept {
    return {wide_xz::from(piece.extent().minimum), wide_xz::from(piece.extent().maximum)};
}

bool overlap_pieces(const fp::FpScope& scope, std::span<water_domain_piece* const> pieces, std::size_t split,
                    water_pair_budget& pairs, std::pmr::memory_resource& scratch,
                    scene_acquisition_admission::workspace* work = nullptr) {
    constexpr std::uint64_t bound_bytes = 160;
    static_assert(sizeof(water_geometry::bounds) <= bound_bytes);
    if (work)
        work->reserve(bound_bytes * pieces.size());
    std::pmr::vector<water_geometry::bounds> boxes(&scratch);
    boxes.reserve(pieces.size());
    for (const auto* piece : pieces)
        boxes.push_back(bounds_of(*piece));
    return visit_water_bound_pairs(
        boxes, pairs, scratch,
        [&](std::size_t first, std::size_t second) {
            return first < split && second >= split &&
                   intersect_parts(scope, *pieces[first], *pieces[second], pairs, scratch);
        },
        work);
}

} // namespace

bool water_domains_overlap(const fp::FpScope& scope, water_domain_pair domains, water_pair_budget& pairs,
                           std::pmr::memory_resource& scratch) {
    if (!water_geometry::overlaps(domains.first.extent, domains.second.extent))
        return false;
    const auto boundary = domains.first.pieces.size();
    std::pmr::vector<water_domain_piece*> pieces(&scratch);
    pieces.reserve(boundary + domains.second.pieces.size());
    for (auto& piece : domains.first.pieces)
        pieces.push_back(&piece);
    for (auto& piece : domains.second.pieces)
        pieces.push_back(&piece);
    return overlap_pieces(scope, pieces, boundary, pairs, scratch);
}

bool water_footprint_overlap::meets(const fp::FpScope& scope, water_domain_shape& footprint, water_pair_budget& pairs,
                                    std::pmr::memory_resource& memory) {
    const auto& box = footprint.pieces.front().extent();
    if (!water_geometry::overlaps(body_.extent, box))
        return false;
    if (body_.pieces.size() <= 8)
        return water_domains_overlap(scope, {body_, footprint}, pairs, memory);
    if (!index_) {
        if (work_)
            index_work_.emplace(work_->subscope());
        index_.emplace(std::span<const water_domain_piece>(body_.pieces), index_work_ ? &*index_work_ : nullptr);
    }

    std::optional<scene_acquisition_admission::workspace> scratch;
    if (work_)
        scratch.emplace(work_->subscope());
    const auto selected =
        index_->overlapping(bounds_of(footprint.pieces.front()), &pairs, scratch ? &*scratch : nullptr);
    if (selected.empty())
        return false;
    constexpr std::uint64_t candidate_bytes = 8;
    static_assert(sizeof(water_domain_piece*) <= candidate_bytes);
    if (scratch)
        scratch->reserve(candidate_bytes * (selected.size() + 1));
    std::pmr::vector<water_domain_piece*> pieces(&memory);
    pieces.reserve(selected.size() + 1);
    for (const auto i : selected)
        pieces.push_back(&body_.pieces[i]);
    pieces.push_back(&footprint.pieces.front());
    return overlap_pieces(scope, pieces, selected.size(), pairs, memory, scratch ? &*scratch : nullptr);
}

} // namespace khaoz::worlddata::map
