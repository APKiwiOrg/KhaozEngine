#pragma once

#include <bit>
#include <cstddef>
#include <span>
#include <utility>

namespace khaoz::worlddata::tiles {

/// The sort behind List<T>.Sort(Comparison<T>) in .NET 10, step for step, because it decides the order of equal items:
/// https://github.com/dotnet/runtime/blob/v10.0.16/src/libraries/System.Private.CoreLib/src/System/Collections/Generic/ArraySortHelper.cs
template <class Item, class Less> class list_sorter {
  public:
    explicit list_sorter(const Less& less) : less_(less) {}

    void sort(std::span<Item> items) const {
        if (items.size() > 1)
            partition_down(items, 2 * static_cast<int>(std::bit_width(items.size())));
    }

  private:
    static constexpr std::size_t most_for_insertion = 16;

    void partition_down(std::span<Item> items, int depth_limit) const {
        while (items.size() > 1) {
            if (items.size() == 2)
                return put_in_order(items, 0, 1);
            if (items.size() == 3) {
                put_in_order(items, 0, 1);
                put_in_order(items, 0, 2);
                return put_in_order(items, 1, 2);
            }
            if (items.size() <= most_for_insertion)
                return insert_each(items);
            if (depth_limit == 0)
                return sort_heap(items);
            --depth_limit;
            const auto pivot = partition(items);
            partition_down(items.subspan(pivot + 1), depth_limit);
            items = items.first(pivot);
        }
    }

    void put_in_order(std::span<Item> items, std::size_t first, std::size_t second) const {
        if (less_(items[second], items[first]))
            std::swap(items[first], items[second]);
    }

    void insert_each(std::span<Item> items) const {
        for (std::size_t next = 1; next < items.size(); ++next) {
            const Item item = items[next];
            auto place = next;
            for (; place > 0 && less_(item, items[place - 1]); --place)
                items[place] = items[place - 1];
            items[place] = item;
        }
    }

    /// The place of the pivot. Everything before it is no greater, and everything after it is no less.
    std::size_t partition(std::span<Item> items) const {
        const auto last = items.size() - 1, middle = last / 2, parked = last - 1;
        put_in_order(items, 0, middle);
        put_in_order(items, 0, last);
        put_in_order(items, middle, last);
        const Item pivot = items[middle];
        std::swap(items[middle], items[parked]);
        std::size_t left = 0, right = parked;
        while (left < right) {
            while (less_(items[++left], pivot)) {
            }
            while (less_(pivot, items[--right])) {
            }
            if (left >= right)
                break;
            std::swap(items[left], items[right]);
        }
        std::swap(items[left], items[parked]);
        return left;
    }

    void sort_heap(std::span<Item> items) const {
        for (auto root = items.size() / 2; root >= 1; --root)
            sift_down(items, root);
        for (auto size = items.size(); size > 1; --size) {
            std::swap(items[0], items[size - 1]);
            sift_down(items.first(size - 1), 1);
        }
    }

    /// Roots count from one.
    void sift_down(std::span<Item> items, std::size_t root) const {
        const Item item = items[root - 1];
        while (root <= items.size() / 2) {
            auto child = 2 * root;
            if (child < items.size() && less_(items[child - 1], items[child]))
                ++child;
            if (!less_(item, items[child - 1]))
                break;
            items[root - 1] = items[child - 1];
            root = child;
        }
        items[root - 1] = item;
    }

    const Less& less_;
};

/// Orders the items as that sort does. Equal ones keep no particular order, only the same one as in .NET.
template <class Item, class Less> void sort_as_list(std::span<Item> items, const Less& less) {
    list_sorter<Item, Less>(less).sort(items);
}

} // namespace khaoz::worlddata::tiles
