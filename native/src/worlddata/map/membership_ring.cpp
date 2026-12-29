#include "membership_ring.hpp"

#include "bounds_stab_index.hpp"
#include "membership_byte_sizes.hpp"
#include "membership_ring_crossing.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <set>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

bool within(exact_xz point, exact_xz a, exact_xz b) noexcept {
    return between(point.x, a.x, b.x) && between(point.z, a.z, b.z);
}

namespace charge = membership_byte_sizes;

ring_fault sweep_ring(const fp::FpScope& scope, std::span<const exact_xz> ring, ring_charge_callback pairs,
                      std::pmr::memory_resource& memory, std::size_t bytes, membership_byte_refusal* refusal) {
    const auto count = ring.size();
    std::pmr::vector<membership_rect> boxes(count, &memory);
    std::pmr::vector<exact_value> zs(&memory);
    zs.reserve(2 * count);
    std::pmr::vector<std::size_t> enter(count, &memory), exit(count, &memory);
    for (std::size_t i = 0; i < count; ++i) {
        boxes[i] = ring_edge_box(ring[i], ring[(i + 1) % count]);
        zs.push_back(boxes[i].minimum.z);
        zs.push_back(boxes[i].maximum.z);
        enter[i] = exit[i] = i;
    }
    std::ranges::sort(zs);
    zs.erase(std::unique(zs.begin(), zs.end()), zs.end());
    std::ranges::sort(
        enter, [&](auto a, auto b) { return std::pair{boxes[a].minimum.x, a} < std::pair{boxes[b].minimum.x, b}; });
    std::ranges::sort(
        exit, [&](auto a, auto b) { return std::pair{boxes[a].maximum.x, a} < std::pair{boxes[b].maximum.x, b}; });
    const auto index_size = std::bit_ceil(zs.size());
    std::size_t places = 0;
    std::pmr::vector<edge_span> spans(&memory);
    spans.reserve(count);
    for (const auto& box : boxes) {
        const auto low = static_cast<std::size_t>(std::ranges::lower_bound(zs, box.minimum.z) - zs.begin());
        const auto high = static_cast<std::size_t>(std::ranges::lower_bound(zs, box.maximum.z) - zs.begin());
        spans.push_back(ring_stab_index::layout(index_size, {low, high, 0}, places));
    }
    using low_edge = std::pair<std::size_t, std::size_t>;
    static_assert(sizeof(low_edge) <= 2 * charge::rank);
    if (refusal != nullptr &&
        (!reserve_membership_bytes(2 * index_size, charge::ring_node, bytes, refusal) ||
         !reserve_membership_bytes(places, charge::ring_place, bytes, refusal) ||
         !reserve_membership_bytes(places + 1, charge::ring_live_edge + charge::tree_links, bytes, refusal) ||
         !reserve_membership_bytes(count + 1, 2 * charge::rank + charge::tree_links, bytes, refusal)))
        return ring_fault::byte_capacity;
    ring_stab_index index(zs.size(), memory, places);
    std::pmr::set<low_edge> by_low(&memory);
    auto result = ring_fault::none;
    std::size_t retired = 0;
    for (const auto current : enter) {
        while (retired < count && boxes[exit[retired]].maximum.x < boxes[current].minimum.x) {
            const auto exited = exit[retired++];
            by_low.erase({spans[exited].low, exited});
            index.remove(spans[exited], exited);
        }
        const auto& span = spans[current];
        const auto passes = [&](std::size_t other, bool candidate) {
            if (!pairs.charge()) {
                result = ring_fault::pair_capacity;
                return false;
            }
            const auto gap = current > other ? current - other : other - current;
            if (candidate && gap != 1 && gap != count - 1 && boxes[current].touches(boxes[other]) &&
                ring_edges_meet(scope, ring[current], ring[(current + 1) % count], ring[other],
                                ring[(other + 1) % count])) {
                result = ring_fault::self_intersects;
                return false;
            }
            return true;
        };
        for (auto it = by_low.lower_bound({span.low, 0}); it != by_low.end() && it->first <= span.high; ++it)
            if (!passes(it->second, true))
                return result;
        if (!index.at(span.low, [&](std::size_t other) { return passes(other, spans[other].low < span.low); }))
            return result;
        by_low.emplace(span.low, current);
        index.add(span, current);
    }
    return ring_fault::none;
}

/// The faults that one corner or the whole area shows.
ring_fault corner_fault(const fp::FpScope& scope, std::span<const exact_xz> ring) noexcept {
    const auto count = ring.size();
    const auto apart = std::ranges::find_if(ring, [&](exact_xz point) { return point != ring.front(); });
    if (apart == ring.end() || std::ranges::none_of(ring, [&](exact_xz point) {
            return exact_affine::orientation(scope, ring.front(), *apart, point).sign != 0;
        }))
        return ring_fault::zero_area;
    for (std::size_t i = 0; i < count; ++i)
        if (ring_corner_folds(scope, ring[i == 0 ? count - 1 : i - 1], ring[i], ring[(i + 1) % count]))
            return ring_fault::self_intersects;
    return ring_fault::none;
}

} // namespace

bool ring_corner_folds(const fp::FpScope& scope, exact_xz a, exact_xz b, exact_xz c) noexcept {
    return a == b ||
           (exact_affine::orientation(scope, a, b, c).sign == 0 && (a == c || within(c, a, b) || within(a, b, c)));
}

bool ring_edges_meet(const fp::FpScope& scope, exact_xz a, exact_xz b, exact_xz c, exact_xz d) noexcept {
    const auto ab_c = exact_affine::orientation(scope, a, b, c).sign;
    const auto ab_d = exact_affine::orientation(scope, a, b, d).sign;
    const auto cd_a = exact_affine::orientation(scope, c, d, a).sign;
    const auto cd_b = exact_affine::orientation(scope, c, d, b).sign;
    return (ab_c * ab_d < 0 && cd_a * cd_b < 0) || (ab_c == 0 && within(c, a, b)) || (ab_d == 0 && within(d, a, b)) ||
           (cd_a == 0 && within(a, c, d)) || (cd_b == 0 && within(b, c, d));
}

membership_rect ring_edge_box(exact_xz a, exact_xz b) noexcept {
    return {{std::min(a.x, b.x), std::min(a.z, b.z)}, {std::max(a.x, b.x), std::max(a.z, b.z)}};
}

ring_fault check_ring(const fp::FpScope& scope, std::span<const exact_xz> ring, ring_charge_callback pairs,
                      std::pmr::memory_resource& scratch, std::size_t bytes, membership_byte_refusal* refusal) {
    if (const auto fault = corner_fault(scope, ring); fault != ring_fault::none || ring.size() == 3)
        return fault;
    if (ring.size() > 4)
        return sweep_ring(scope, ring, pairs, scratch, bytes, refusal);
    alignas(std::max_align_t) std::array<std::byte, 4096> own;
    auto* upstream = refusal == nullptr ? &scratch : std::pmr::null_memory_resource();
    std::pmr::monotonic_buffer_resource fixed(own.data(), own.size(), upstream);
    return sweep_ring(scope, ring, pairs, fixed, 0, nullptr);
}

ring_fault check_admitted_ring(const fp::FpScope& scope, std::span<const exact_xz> ring) {
    if (const auto fault = corner_fault(scope, ring); fault != ring_fault::none)
        return fault;
    const auto read = [&](std::size_t vertex, exact_xz& into) {
        into = ring[vertex];
        return true;
    };
    return ring_crosses_itself(scope, ring.size(), read) ? ring_fault::self_intersects : ring_fault::none;
}

ring_fault check_ring(const fp::FpScope& scope, std::span<const exact_xz> ring, ring_pair_budget& pairs,
                      std::pmr::memory_resource& scratch, std::size_t bytes, membership_byte_refusal* refusal) {
    const ring_charge_callback charge{&pairs,
                                      [](void* state) { return static_cast<ring_pair_budget*>(state)->charge(); }};
    return check_ring(scope, ring, charge, scratch, bytes, refusal);
}

} // namespace khaoz::worlddata::map
