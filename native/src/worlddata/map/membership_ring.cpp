#include "membership_ring.hpp"

#include "membership_byte_sizes.hpp"
#include "space_geometry.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <compare>
#include <cstddef>
#include <limits>
#include <set>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

bool within(exact_xz point, exact_xz a, exact_xz b) noexcept {
    return between(point.x, a.x, b.x) && between(point.z, a.z, b.z);
}

struct edge_span {
    std::size_t low;
    std::size_t high;
    std::size_t first_place;
};

namespace charge = membership_byte_sizes;

template <typename Visit> void for_each_node(std::size_t size, const edge_span& span, Visit visit) {
    for (auto l = span.low + size, r = span.high + size + 1; l < r; l /= 2, r /= 2) {
        if (l % 2 != 0)
            visit(l++);
        if (r % 2 != 0)
            visit(--r);
    }
}

/// A segment tree over the distinct Z values. A node hands out its edges in the slot order of the .NET HashSet that
/// the released sweep keeps there, because that order decides whether a crossing or the budget comes first.
class ring_stab_index {
  public:
    ring_stab_index(std::size_t size, std::size_t places, std::pmr::memory_resource& memory)
        : size_(size), nodes_(2 * size, &memory), places_(places, &memory), live_(&memory) {}

    void add(const edge_span& span, std::size_t edge) {
        auto place = span.first_place;
        for_each_node(size_, span, [&](std::size_t node) {
            auto& kept = nodes_[node];
            auto& own = places_[place++];
            if (kept.freed == none) {
                own.slot = kept.used++;
            } else {
                const auto& reused = places_[kept.freed];
                own.slot = reused.slot;
                kept.freed = reused.next;
            }
            live_.insert({node, own.slot, edge});
        });
    }

    void remove(const edge_span& span, std::size_t edge) {
        auto place = span.first_place;
        for_each_node(size_, span, [&](std::size_t node) {
            auto& own = places_[place];
            live_.erase({node, own.slot, edge});
            own.next = std::exchange(nodes_[node].freed, place++);
        });
    }

    template <typename Visit> [[nodiscard]] bool at(std::size_t point, Visit visit) const {
        for (auto node = point + size_; node != 0; node /= 2)
            for (auto it = live_.lower_bound({node, 0, 0}); it != live_.end() && it->node == node; ++it)
                if (!visit(it->edge))
                    return false;
        return true;
    }

  private:
    static constexpr auto none = std::numeric_limits<std::size_t>::max();

    struct node_slots {
        std::size_t used = 0;
        std::size_t freed = none;
    };
    struct place {
        std::size_t slot = 0;
        std::size_t next = none;
    };
    struct live_edge {
        std::size_t node;
        std::size_t slot;
        std::size_t edge;

        auto operator<=>(const live_edge&) const noexcept = default;
    };

    static_assert(sizeof(node_slots) <= charge::ring_node);
    static_assert(sizeof(place) <= charge::ring_place);
    static_assert(sizeof(live_edge) <= charge::ring_live_edge);

    std::size_t size_;
    std::pmr::vector<node_slots> nodes_;
    std::pmr::vector<place> places_;
    std::pmr::set<live_edge> live_;
};

ring_fault sweep_ring(const fp::FpScope& scope, std::span<const exact_xz> ring, ring_pair_budget& pairs,
                      std::pmr::memory_resource& memory, std::size_t bytes, membership_byte_refusal* refusal) {
    const auto count = ring.size();
    constexpr auto edge_bytes =
        charge::exact_rectangle + 2 * charge::exact_value + 2 * charge::rank + charge::ring_span;
    static_assert(sizeof(membership_rect) <= charge::exact_rectangle);
    static_assert(sizeof(exact_value) <= charge::exact_value);
    static_assert(sizeof(edge_span) <= charge::ring_span);
    if (refusal != nullptr && !reserve_membership_bytes(count, edge_bytes, bytes, refusal))
        return ring_fault::byte_capacity;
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
        spans.push_back({low, high, places});
        for_each_node(index_size, spans.back(), [&](std::size_t) { ++places; });
    }
    using low_edge = std::pair<std::size_t, std::size_t>;
    static_assert(sizeof(low_edge) <= 2 * charge::rank);
    if (refusal != nullptr &&
        (!reserve_membership_bytes(2 * index_size, charge::ring_node, bytes, refusal) ||
         !reserve_membership_bytes(places, charge::ring_place, bytes, refusal) ||
         !reserve_membership_bytes(places + 1, charge::ring_live_edge + charge::tree_links, bytes, refusal) ||
         !reserve_membership_bytes(count + 1, 2 * charge::rank + charge::tree_links, bytes, refusal)))
        return ring_fault::byte_capacity;
    ring_stab_index index(index_size, places, memory);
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

ring_fault check_ring(const fp::FpScope& scope, std::span<const exact_xz> ring, ring_pair_budget& pairs,
                      std::pmr::memory_resource& scratch, std::size_t bytes, membership_byte_refusal* refusal) {
    const auto count = ring.size();
    const auto apart = std::ranges::find_if(ring, [&](exact_xz point) { return point != ring.front(); });
    if (apart == ring.end() || std::ranges::none_of(ring, [&](exact_xz point) {
            return exact_affine::orientation(scope, ring.front(), *apart, point).sign != 0;
        }))
        return ring_fault::zero_area;
    for (std::size_t i = 0; i < count; ++i)
        if (ring_corner_folds(scope, ring[i == 0 ? count - 1 : i - 1], ring[i], ring[(i + 1) % count]))
            return ring_fault::self_intersects;
    if (count == 3)
        return ring_fault::none;
    if (count > 4)
        return sweep_ring(scope, ring, pairs, scratch, bytes, refusal);
    alignas(std::max_align_t) std::array<std::byte, 4096> own;
    auto* upstream = refusal == nullptr ? &scratch : std::pmr::null_memory_resource();
    std::pmr::monotonic_buffer_resource fixed(own.data(), own.size(), upstream);
    return sweep_ring(scope, ring, pairs, fixed, 0, nullptr);
}

} // namespace khaoz::worlddata::map
