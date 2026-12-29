#include "skeleton_sort.hpp"

#include <bit>
#include <cstddef>
#include <cstdint>
#include <span>
#include <utility>

namespace khaoz::render::gltf {
namespace {

using nodes = std::span<std::uint32_t>;
using depths = std::span<const std::uint16_t>;

void order_pair(std::uint32_t& left, std::uint32_t& right, depths depth) noexcept {
    if (depth[left] > depth[right])
        std::swap(left, right);
}

void sort_small(nodes items, depths depth) noexcept {
    if (items.size() == 2) {
        order_pair(items[0], items[1], depth);
        return;
    }
    if (items.size() == 3) {
        order_pair(items[0], items[1], depth);
        order_pair(items[0], items[2], depth);
        order_pair(items[1], items[2], depth);
        return;
    }
    for (std::size_t i = 1; i < items.size(); ++i) {
        const auto node = items[i];
        auto slot = i;
        while (slot > 0 && depth[node] < depth[items[slot - 1]]) {
            items[slot] = items[slot - 1];
            --slot;
        }
        items[slot] = node;
    }
}

std::size_t partition(nodes items, depths depth) noexcept {
    const auto last = items.size() - 1;
    const auto middle = last / 2;
    order_pair(items.front(), items[middle], depth);
    order_pair(items.front(), items.back(), depth);
    order_pair(items[middle], items.back(), depth);
    const auto pivot = depth[items[middle]];
    std::swap(items[middle], items[last - 1]);

    std::size_t left = 0, right = last - 1;
    while (left < right) {
        do {
            ++left;
        } while (depth[items[left]] < pivot);
        do {
            --right;
        } while (pivot < depth[items[right]]);
        if (left >= right)
            break;
        std::swap(items[left], items[right]);
    }
    if (left != last - 1)
        std::swap(items[left], items[last - 1]);
    return left;
}

void sift(nodes items, std::size_t root, depths depth) noexcept {
    const auto node = items[root];
    while (root < items.size() / 2) {
        auto child = 2 * root + 1;
        if (child + 1 < items.size() && depth[items[child]] < depth[items[child + 1]])
            ++child;
        if (depth[node] >= depth[items[child]])
            break;
        items[root] = items[child];
        root = child;
    }
    items[root] = node;
}

void heap_sort(nodes items, depths depth) noexcept {
    for (std::size_t parent = items.size() / 2; parent > 0; --parent)
        sift(items, parent - 1, depth);
    while (items.size() > 1) {
        std::swap(items.front(), items.back());
        items = items.first(items.size() - 1);
        sift(items, 0, depth);
    }
}

// Equal-depth nodes land in the slots chosen by .NET's ArraySortHelper with a comparison.
void intro_sort(nodes items, depths depth, int remaining) noexcept {
    while (items.size() > 1) {
        if (items.size() <= 16) {
            sort_small(items, depth);
            return;
        }
        if (remaining == 0) {
            heap_sort(items, depth);
            return;
        }
        --remaining;
        const auto pivot = partition(items, depth);
        intro_sort(items.subspan(pivot + 1), depth, remaining);
        items = items.first(pivot);
    }
}

} // namespace

void sort_skeleton_nodes(std::span<std::uint32_t> items, std::span<const std::uint16_t> depth) noexcept {
    intro_sort(items, depth, 2 * std::bit_width(static_cast<std::uint32_t>(items.size())));
}

} // namespace khaoz::render::gltf
