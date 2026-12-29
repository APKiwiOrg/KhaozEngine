#pragma once

#include "membership_ring.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <span>

namespace khaoz::worlddata::map {

/// Compares every two edges that are not neighbours in blocks of a fixed size, so no ring needs storage of its own.
/// A vertex that cannot be read counts as a crossing.
template <typename Read> bool ring_crosses_itself(const fp::FpScope& scope, std::size_t count, const Read& read) {
    constexpr std::size_t block = 64;
    std::array<exact_xz, block + 1> points;
    std::array<membership_rect, block> boxes;
    for (std::size_t first = 0; first < count; first += block) {
        const auto size = std::min(block, count - first), last = first + size;
        if (!read(first, points[0]))
            return true;
        for (std::size_t i = 0; i < size; ++i) {
            if (!read((first + i + 1) % count, points[i + 1]))
                return true;
            boxes[i] = ring_edge_box(points[i], points[i + 1]);
        }
        auto reach = boxes[0];
        for (const auto& box : std::span{boxes}.first(size)) {
            reach = {ring_edge_box(reach.minimum, box.minimum).minimum,
                     ring_edge_box(reach.maximum, box.maximum).maximum};
        }
        const auto meets = [&](std::size_t edge, exact_xz from, exact_xz to, std::size_t earlier) {
            const auto box = ring_edge_box(from, to);
            if (!reach.touches(box))
                return false;
            for (std::size_t i = 0; i < earlier; ++i)
                if (first + i + 1 != edge && (first + i != 0 || edge != count - 1) && boxes[i].touches(box) &&
                    ring_edges_meet(scope, points[i], points[i + 1], from, to))
                    return true;
            return false;
        };
        for (std::size_t i = 2; i < size; ++i)
            if (meets(first + i, points[i], points[i + 1], i))
                return true;
        auto from = points[size];
        for (auto edge = last; edge < count; ++edge) {
            exact_xz to;
            if (!read((edge + 1) % count, to) || meets(edge, from, to, size))
                return true;
            from = to;
        }
    }
    return false;
}

} // namespace khaoz::worlddata::map
