#pragma once

#include "membership_byte_sizes.hpp"

#include <bit>
#include <compare>
#include <cstddef>
#include <limits>
#include <memory_resource>
#include <set>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {

struct edge_span {
    std::size_t low;
    std::size_t high;
    std::size_t first_place;
};

/// A segment tree over the distinct Z values. A node hands out its edges in the slot order of the .NET HashSet that
/// the released sweep keeps there, because that order decides whether a crossing or the budget comes first.
class ring_stab_index {
  public:
    ring_stab_index(std::size_t points, std::pmr::memory_resource& memory, std::size_t places = 0)
        : size_(std::bit_ceil(points)), nodes_(2 * size_, &memory), places_(places, &memory), live_(&memory) {}

    [[nodiscard]] static edge_span layout(std::size_t width, std::size_t low, std::size_t high, std::size_t& places) {
        const edge_span span{low, high, places};
        for_each_node(width, span, [&](std::size_t) { ++places; });
        return span;
    }

    [[nodiscard]] edge_span span_of(std::size_t low, std::size_t high) {
        auto count = places_.size();
        const auto span = layout(size_, low, high, count);
        places_.resize(count);
        return span;
    }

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

    static_assert(sizeof(node_slots) <= membership_byte_sizes::ring_node);
    static_assert(sizeof(place) <= membership_byte_sizes::ring_place);
    static_assert(sizeof(live_edge) <= membership_byte_sizes::ring_live_edge);

    template <typename Visit> static void for_each_node(std::size_t width, const edge_span& span, Visit visit) {
        for (auto l = span.low + width, r = span.high + width + 1; l < r; l /= 2, r /= 2) {
            if (l % 2 != 0)
                visit(l++);
            if (r % 2 != 0)
                visit(--r);
        }
    }

    std::size_t size_;
    std::pmr::vector<node_slots> nodes_;
    std::pmr::vector<place> places_;
    std::pmr::set<live_edge> live_;
};

} // namespace khaoz::worlddata::map
