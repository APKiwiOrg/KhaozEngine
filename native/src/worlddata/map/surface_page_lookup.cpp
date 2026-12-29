#include "surface_page_lookup.hpp"

#include <algorithm>
#include <bit>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

std::optional<refusal> spend(std::int64_t& count, std::int64_t limit, std::string_view name) {
    if (count >= limit)
        return refusal(refusal_reason::work_capacity_exceeded).budget(name).actual_count(count + 1).limit(limit);
    ++count;
    return {};
}

template <typename Less> void down_heap(std::span<std::size_t> items, std::size_t at, Less less) {
    const auto value = items[at];
    while (at < items.size() / 2) {
        auto child = at * 2 + 1;
        if (child + 1 < items.size() && less(items[child], items[child + 1]))
            ++child;
        if (!less(value, items[child]))
            break;
        items[at] = items[child];
        at = child;
    }
    items[at] = value;
}

template <typename Less> void heap_sort(std::span<std::size_t> items, Less less) {
    for (auto depth = items.size() / 2; depth != 0; --depth)
        down_heap(items, depth - 1, less);
    while (items.size() > 1) {
        std::swap(items.front(), items.back());
        items = items.first(items.size() - 1);
        down_heap(items, 0, less);
    }
}

template <typename Less> void sort_small(std::span<std::size_t> items, Less less) {
    const auto swap_if = [&](std::size_t a, std::size_t b) {
        if (less(items[b], items[a]))
            std::swap(items[a], items[b]);
    };
    if (items.size() <= 3) {
        if (items.size() > 1)
            swap_if(0, 1);
        if (items.size() == 3) {
            swap_if(0, 2);
            swap_if(1, 2);
        }
        return;
    }
    for (std::size_t i = 1; i < items.size(); ++i) {
        const auto item = items[i];
        auto at = i;
        while (at != 0 && less(item, items[at - 1])) {
            items[at] = items[at - 1];
            --at;
        }
        items[at] = item;
    }
}

template <typename Less> std::size_t partition(std::span<std::size_t> items, Less less) {
    const auto last = items.size() - 1;
    const auto mid = last / 2;
    const auto swap_if = [&](std::size_t a, std::size_t b) {
        if (less(items[b], items[a]))
            std::swap(items[a], items[b]);
    };
    swap_if(0, mid);
    swap_if(0, last);
    swap_if(mid, last);
    const auto pivot = items[mid];
    std::swap(items[mid], items[last - 1]);
    std::size_t low = 0;
    auto high = last - 1;
    while (low < high) {
        while (less(items[++low], pivot)) {
        }
        while (less(pivot, items[--high])) {
        }
        if (low >= high)
            break;
        std::swap(items[low], items[high]);
    }
    std::swap(items[low], items[last - 1]);
    return low;
}

// The managed lookup uses Array.Sort on one coordinate, so ties follow CoreLib's introsort permutation.
template <typename Less> void sort_lookup_axis(std::span<std::size_t> items, std::size_t depth, Less less) {
    while (items.size() > 16) {
        if (depth == 0) {
            heap_sort(items, less);
            return;
        }
        --depth;
        const auto pivot = partition(items, less);
        sort_lookup_axis(items.subspan(pivot + 1), depth, less);
        items = items.first(pivot);
    }
    sort_small(items, less);
}

surface_slot_rect enclosing(surface_slot_rect a, surface_slot_rect b) {
    return {std::min(a.min_x, b.min_x), std::min(a.min_z, b.min_z), std::max(a.max_x, b.max_x),
            std::max(a.max_z, b.max_z)};
}

} // namespace

std::optional<refusal> surface_page_budget::before_metadata(std::size_t count) noexcept {
    const auto limit = ceiling(limit_);
    if (count == 0)
        return {};
    if (metadata_ > limit)
        return refusal(refusal_reason::work_capacity_exceeded)
            .budget("MaxPageMetadataChecks")
            .actual_count(metadata_ + 1)
            .limit(limit);
    if (count > static_cast<std::uint64_t>(limit - metadata_)) {
        metadata_ = limit;
        return refusal(refusal_reason::work_capacity_exceeded)
            .budget("MaxPageMetadataChecks")
            .actual_count(limit + 1)
            .limit(limit);
    }
    metadata_ += static_cast<std::int64_t>(count);
    return {};
}
std::optional<refusal> surface_page_budget::before_visit() noexcept { return spend(visits_, limit_, "MaxPageReads"); }
std::optional<refusal> surface_page_budget::before_range() noexcept {
    return spend(ranges_, ceiling(limit_), "MaxPageRangeOperations");
}
std::optional<refusal> surface_page_budget::before_read() noexcept { return spend(attempts_, limit_, "MaxPageReads"); }

namespace surface_detail {

void page_lookup::build(std::span<const directory_page_ref> sorted) {
    if (sorted.empty())
        return;
    // Each extra page on a surface adds one branch to its tree.
    auto node_count = sorted.size();
    for (std::size_t i = 1; i < sorted.size(); ++i)
        if (sorted[i].surface_id == sorted[i - 1].surface_id)
            ++node_count;
    nodes_.resize(node_count);

    std::size_t next_node = 0;
    std::vector<std::size_t> order;
    for (std::size_t first = 0; first < sorted.size();) {
        auto end = first + 1;
        while (end < sorted.size() && sorted[end].surface_id == sorted[first].surface_id)
            ++end;
        order.clear();
        for (auto i = first; i < end; ++i)
            order.push_back(i);
        roots_.emplace(sorted[first].surface_id, build_node(sorted, order, true, next_node));
        first = end;
    }
}

std::size_t page_lookup::build_node(std::span<const directory_page_ref> refs, std::span<std::size_t> order, bool by_x,
                                    std::size_t& next_node) {
    if (order.size() == 1) {
        const auto index = order.front();
        nodes_[next_node] = {refs[index].covers, index, 0, true};
        return next_node++;
    }
    sort_lookup_axis(
        order, 2 * static_cast<std::size_t>(std::bit_width(order.size())), [&](std::size_t a, std::size_t b) {
            return by_x ? refs[a].covers.min_x < refs[b].covers.min_x : refs[a].covers.min_z < refs[b].covers.min_z;
        });
    const auto mid = order.size() / 2;
    const auto left = build_node(refs, order.first(mid), !by_x, next_node);
    const auto right = build_node(refs, order.subspan(mid), !by_x, next_node);
    nodes_[next_node] = {enclosing(nodes_[left].bounds, nodes_[right].bounds), left, right, false};
    return next_node++;
}

std::optional<refusal> page_lookup::covering(std::span<const directory_page_ref> sorted, std::string_view surface,
                                             surface_slot_rect slots, surface_page_budget* budget,
                                             const covering_surface_page& visitor) const {
    const auto root = roots_.find(surface);
    return root == roots_.end() ? std::nullopt : visit(sorted, root->second, slots, budget, visitor);
}

std::optional<refusal> page_lookup::visit(std::span<const directory_page_ref> refs, std::size_t index,
                                          surface_slot_rect slots, surface_page_budget* budget,
                                          const covering_surface_page& visitor) const {
    if (budget) {
        if (auto limit = budget->before_metadata())
            return limit;
    }
    const auto& node = nodes_[index];
    if (!node.bounds.overlaps(slots))
        return {};
    if (node.leaf)
        return visitor(refs[node.left]);
    if (auto failure = visit(refs, node.left, slots, budget, visitor))
        return failure;
    return visit(refs, node.right, slots, budget, visitor);
}

const directory_page_ref* page_lookup::containing(std::span<const directory_page_ref> sorted,
                                                  patch_key_view key) const noexcept {
    const auto root = roots_.find(key.surface_id);
    return root == roots_.end() ? nullptr : find_point(sorted, root->second, key);
}

const directory_page_ref* page_lookup::find_point(std::span<const directory_page_ref> refs, std::size_t index,
                                                  patch_key_view key) const noexcept {
    const auto& node = nodes_[index];
    if (!node.bounds.contains(key.slot_x, key.slot_z))
        return nullptr;
    if (node.leaf)
        return &refs[node.left];
    if (const auto* left = find_point(refs, node.left, key))
        return left;
    return find_point(refs, node.right, key);
}

} // namespace surface_detail
} // namespace khaoz::worlddata::map
