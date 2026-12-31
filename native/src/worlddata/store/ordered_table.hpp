#pragma once

#include "block_key.hpp"

#include <algorithm>
#include <array>
#include <atomic>
#include <bit>
#include <cstddef>
#include <iterator>
#include <limits>
#include <memory>
#include <ranges>
#include <span>
#include <utility>
#include <vector>

namespace khaoz::worlddata {

inline constexpr block_key first_block_key{0, 0, std::numeric_limits<int32_t>::min(),
                                           std::numeric_limits<int32_t>::min(), 0};
inline constexpr block_key last_block_key{std::numeric_limits<uint16_t>::max(), std::numeric_limits<uint16_t>::max(),
                                          std::numeric_limits<int32_t>::max(), std::numeric_limits<int32_t>::max(),
                                          std::numeric_limits<uint32_t>::max()};

constexpr block_key kind_boundary(block_key key, block_key boundary) noexcept {
    return {key.area, key.kind, boundary.x, boundary.z, boundary.index};
}

struct table_summary {
    std::size_t size = 0;
    uint64_t generation = 0;
    uint32_t candidates = 0;

    void add(table_summary next) noexcept {
        size += next.size;
        generation = std::max(generation, next.generation);
        candidates |= next.candidates;
    }
};

template <class Row> struct table_row {
    static block_key key(const Row& row) noexcept { return row.key; }
    static table_summary summarize(const Row&) noexcept { return {1}; }
};

/// Sorted pages split by the first differing key digit, with shared immutable branches and leaves.
template <class Row, class Traits = table_row<Row>> class ordered_table {
    static constexpr unsigned digits = 32, fanout = 16;
    static constexpr std::size_t page_size = 64;

    struct node;
    using node_ptr = std::shared_ptr<const node>;
    using children = std::array<node_ptr, fanout>;

    struct node {
        block_key first, last;
        table_summary summary;
        unsigned split;
        mutable std::array<std::atomic_uint64_t, 2> proofs{};
    };

    struct leaf : node {
        explicit leaf(std::vector<Row> values)
            : node{Traits::key(values.front()), Traits::key(values.back()), summarize(values), digits},
              rows(std::move(values)) {}

        static table_summary summarize(const std::vector<Row>& rows) noexcept {
            table_summary summary;
            for (const auto& row : rows)
                summary.add(Traits::summarize(row));
            return summary;
        }

        std::vector<Row> rows;
    };

    struct branch : node {
        branch(unsigned split_digit, children branches)
            : node{(*std::ranges::find_if(branches, has_child_page))->first,
                   (*std::ranges::find_if(branches | std::views::reverse, has_child_page))->last, summarize(branches),
                   split_digit},
              slots(std::move(branches)) {}

        static bool has_child_page(const node_ptr& child) noexcept { return child != nullptr; }

        static table_summary summarize(const children& slots) noexcept {
            table_summary summary;
            for (const auto& child : slots)
                if (child)
                    summary.add(child->summary);
            return summary;
        }

        children slots;
    };

    static std::array<uint32_t, 4> words(block_key key) noexcept {
        constexpr uint32_t bias = uint32_t{1} << 31u;
        return {(uint32_t{key.area} << 16u) | key.kind, static_cast<uint32_t>(key.x) ^ bias,
                static_cast<uint32_t>(key.z) ^ bias, key.index};
    }

    static unsigned digit(block_key key, unsigned key_digit) noexcept {
        return (words(key)[key_digit / 8u] >> (28u - 4u * (key_digit % 8u))) & (fanout - 1u);
    }

    static unsigned differing_digit(block_key first, block_key last) noexcept {
        const auto left = words(first), right = words(last);
        for (unsigned word = 0; word < left.size(); ++word)
            if (const auto word_delta = left[word] ^ right[word])
                return 8u * word + static_cast<unsigned>(std::countl_zero(word_delta)) / 4u;
        return digits;
    }

    static auto located(const std::vector<Row>& rows, block_key key) noexcept {
        return std::ranges::lower_bound(rows, key, {}, Traits::key);
    }

    static node_ptr make_pages(std::vector<Row> rows) {
        if (rows.size() <= page_size)
            return std::make_shared<const leaf>(std::move(rows));
        const auto split = differing_digit(Traits::key(rows.front()), Traits::key(rows.back()));
        children slots;
        for (auto first = rows.begin(); first != rows.end();) {
            const auto slot = digit(Traits::key(*first), split);
            const auto next =
                std::find_if(first, rows.end(), [&](const Row& row) { return digit(Traits::key(row), split) != slot; });
            slots[slot] = make_pages(std::vector<Row>(std::make_move_iterator(first), std::make_move_iterator(next)));
            first = next;
        }
        return std::make_shared<const branch>(split, std::move(slots));
    }

    static node_ptr replace(const node_ptr& subtree, Row row) {
        const auto key = Traits::key(row);
        if (!subtree)
            return std::make_shared<const leaf>(std::vector<Row>{std::move(row)});
        if (subtree->split == digits) {
            const auto& previous = static_cast<const leaf&>(*subtree).rows;
            const auto row_location = located(previous, key);
            std::vector<Row> rows;
            rows.reserve(previous.size() + 1);
            rows.insert(rows.end(), previous.begin(), row_location);
            rows.push_back(std::move(row));
            rows.insert(rows.end(),
                        row_location != previous.end() && Traits::key(*row_location) == key ? row_location + 1
                                                                                            : row_location,
                        previous.end());
            return make_pages(std::move(rows));
        }
        const auto split = differing_digit(subtree->first, key);
        if (split < subtree->split) {
            children slots;
            slots[digit(subtree->first, split)] = subtree;
            slots[digit(key, split)] = replace({}, std::move(row));
            return std::make_shared<const branch>(split, std::move(slots));
        }
        auto slots = static_cast<const branch&>(*subtree).slots;
        auto& child = slots[digit(key, subtree->split)];
        child = replace(child, std::move(row));
        return std::make_shared<const branch>(subtree->split, std::move(slots));
    }

    static node_ptr remove(const node_ptr& subtree, block_key key) {
        if (!subtree || key < subtree->first || subtree->last < key)
            return subtree;
        if (subtree->split == digits) {
            const auto& previous = static_cast<const leaf&>(*subtree).rows;
            const auto row_location = located(previous, key);
            if (row_location == previous.end() || Traits::key(*row_location) != key)
                return subtree;
            if (previous.size() == 1)
                return {};
            std::vector<Row> rows;
            rows.reserve(previous.size() - 1);
            rows.insert(rows.end(), previous.begin(), row_location);
            rows.insert(rows.end(), row_location + 1, previous.end());
            return std::make_shared<const leaf>(std::move(rows));
        }
        const auto& previous = static_cast<const branch&>(*subtree).slots;
        const auto slot = digit(key, subtree->split);
        auto child = remove(previous[slot], key);
        if (child == previous[slot])
            return subtree;
        auto slots = previous;
        slots[slot] = std::move(child);
        const auto first = std::ranges::find_if(slots, branch::has_child_page);
        if (std::none_of(first + 1, slots.end(), branch::has_child_page))
            return *first;
        return std::make_shared<const branch>(subtree->split, std::move(slots));
    }

    static table_summary summarize(const node* subtree, block_key first, block_key last) noexcept {
        if (!subtree || subtree->last < first || last < subtree->first)
            return {};
        if (first <= subtree->first && subtree->last <= last)
            return subtree->summary;
        table_summary summary;
        if (subtree->split == digits) {
            const auto& rows = static_cast<const leaf&>(*subtree).rows;
            for (auto row = located(rows, first); row != rows.end() && Traits::key(*row) <= last; ++row)
                summary.add(Traits::summarize(*row));
        } else {
            for (const auto& child : static_cast<const branch&>(*subtree).slots)
                summary.add(summarize(child.get(), first, last));
        }
        return summary;
    }

    template <class Predicate>
    static const Row* first_matching(const node* subtree, block_key first, block_key last, uint32_t candidates,
                                     const Predicate& predicate) {
        if (!subtree || subtree->last < first || last < subtree->first ||
            (subtree->summary.candidates & candidates) == 0)
            return nullptr;
        if (subtree->split == digits) {
            const auto& rows = static_cast<const leaf&>(*subtree).rows;
            for (auto row = located(rows, first); row != rows.end() && Traits::key(*row) <= last; ++row)
                if ((Traits::summarize(*row).candidates & candidates) && predicate(*row))
                    return &*row;
        } else {
            for (const auto& child : static_cast<const branch&>(*subtree).slots)
                if (const auto* found = first_matching(child.get(), first, last, candidates, predicate))
                    return found;
        }
        return nullptr;
    }

    template <class Predicate>
    static const Row* first_unproved(const node* subtree, block_key first, block_key last, unsigned slot,
                                     uint64_t stamp, uint32_t candidates, const Predicate& proof) {
        if (!subtree || subtree->last < first || last < subtree->first || !subtree->summary.size ||
            (candidates && (subtree->summary.candidates & candidates) == 0))
            return nullptr;
        if (stamp != 0 && subtree->proofs[slot].load(std::memory_order_relaxed) == stamp)
            return nullptr;
        if (subtree->split == digits) {
            const auto& rows = static_cast<const leaf&>(*subtree).rows;
            for (auto row = located(rows, first); row != rows.end() && Traits::key(*row) <= last; ++row) {
                const auto summary = Traits::summarize(*row);
                if (summary.size && (!candidates || (summary.candidates & candidates)) && !proof(*row))
                    return &*row;
            }
        } else {
            for (const auto& child : static_cast<const branch&>(*subtree).slots)
                if (const auto* found = first_unproved(child.get(), first, last, slot, stamp, candidates, proof))
                    return found;
        }
        if (first <= subtree->first && subtree->last <= last)
            subtree->proofs[slot].store(stamp, std::memory_order_relaxed);
        return nullptr;
    }

  public:
    class cursor {
      public:
        cursor() noexcept = default;
        explicit cursor(const node* root) noexcept : at_(root) {}

        [[nodiscard]] bool empty() const noexcept { return at_ == nullptr; }
        [[nodiscard]] bool page() const noexcept { return at_->split == digits; }
        [[nodiscard]] const Row& row() const noexcept { return static_cast<const leaf&>(*at_).rows[row_]; }
        [[nodiscard]] block_key first() const noexcept { return page() ? Traits::key(row()) : at_->first; }
        [[nodiscard]] block_key last() const noexcept { return at_->last; }
        [[nodiscard]] bool shared_with(const cursor& other) const noexcept {
            return at_ == other.at_ && row_ == other.row_;
        }

        void descend() noexcept {
            const auto* parent = static_cast<const branch*>(at_);
            const auto found = std::ranges::find_if(parent->slots, branch::has_child_page);
            stack_[depth_++] = {parent, static_cast<unsigned>(found - parent->slots.begin())};
            at_ = found->get();
        }

        void skip() noexcept {
            row_ = 0;
            while (depth_) {
                auto& [parent, slot] = stack_[depth_ - 1];
                const auto& slots = parent->slots;
                const auto next = std::find_if(slots.begin() + slot + 1, slots.end(), branch::has_child_page);
                if (next != slots.end()) {
                    slot = static_cast<unsigned>(next - slots.begin());
                    at_ = next->get();
                    return;
                }
                --depth_;
            }
            at_ = nullptr;
        }

        void advance() noexcept {
            if (++row_ == static_cast<const leaf&>(*at_).rows.size())
                skip();
        }

        void seek(block_key first, block_key last) noexcept {
            while (!empty() && at_->first <= last) {
                if (at_->last < first || !at_->summary.size) {
                    skip();
                } else if (!page()) {
                    descend();
                } else {
                    if (Traits::key(row()) < first) {
                        const auto& rows = static_cast<const leaf&>(*at_).rows;
                        row_ = static_cast<std::size_t>(located(rows, first) - rows.begin());
                    }
                    if (Traits::key(row()) > last)
                        break;
                    if (Traits::summarize(row()).size)
                        return;
                    advance();
                }
            }
            at_ = nullptr;
            row_ = 0;
        }

      private:
        struct position {
            const branch* parent;
            unsigned slot;
        };

        const node* at_ = nullptr;
        std::size_t row_ = 0;
        unsigned depth_ = 0;
        std::array<position, digits> stack_{};
    };

    class iterator {
      public:
        using iterator_category = std::forward_iterator_tag;
        using value_type = Row;
        using difference_type = std::ptrdiff_t;
        using reference = const Row&;
        using pointer = const Row*;

        iterator() noexcept = default;
        iterator(cursor first_page, block_key first, block_key last) noexcept : walk_(first_page), last_(last) {
            walk_.seek(first, last_);
        }

        const Row& operator*() const noexcept { return walk_.row(); }
        const Row* operator->() const noexcept { return &walk_.row(); }
        bool operator==(const iterator& other) const noexcept { return walk_.shared_with(other.walk_); }

        iterator& operator++() noexcept {
            walk_.advance();
            walk_.seek(first_block_key, last_);
            return *this;
        }

        iterator operator++(int) noexcept {
            auto previous = *this;
            ++*this;
            return previous;
        }

      private:
        cursor walk_;
        block_key last_{};
    };

    [[nodiscard]] const Row* find(block_key key) const noexcept {
        auto* subtree = root_.get();
        while (subtree && subtree->split != digits)
            subtree = static_cast<const branch&>(*subtree).slots[digit(key, subtree->split)].get();
        if (!subtree)
            return nullptr;
        const auto& rows = static_cast<const leaf&>(*subtree).rows;
        const auto row_location = located(rows, key);
        return row_location != rows.end() && Traits::key(*row_location) == key ? &*row_location : nullptr;
    }

    [[nodiscard]] table_summary summary(block_key first = first_block_key,
                                        block_key last = last_block_key) const noexcept {
        return summarize(root_.get(), first, last);
    }

    [[nodiscard]] const Row& row_at_rank(std::size_t rank) const noexcept {
        auto* current = root_.get();
        while (current->split != digits) {
            for (const auto& child : static_cast<const branch&>(*current).slots) {
                if (!child)
                    continue;
                if (rank < child->summary.size) {
                    current = child.get();
                    break;
                }
                rank -= child->summary.size;
            }
        }
        const auto& rows = static_cast<const leaf&>(*current).rows;
        auto row = rows.begin();
        while (!Traits::summarize(*row).size || rank-- != 0)
            ++row;
        return *row;
    }

    template <class Predicate>
    [[nodiscard]] const Row* first_matching(block_key first, block_key last, uint32_t candidates,
                                            const Predicate& predicate) const {
        return first_matching(root_.get(), first, last, candidates, predicate);
    }

    template <class Predicate>
    [[nodiscard]] const Row* first_unproved(block_key first, block_key last, unsigned slot, uint64_t stamp,
                                            uint32_t candidates, const Predicate& proof) const {
        return first_unproved(root_.get(), first, last, slot, stamp, candidates, proof);
    }

    void set(Row row) { root_ = replace(root_, std::move(row)); }
    void erase(block_key key) { root_ = remove(root_, key); }

    [[nodiscard]] cursor root_cursor() const noexcept { return cursor(root_.get()); }
    [[nodiscard]] iterator begin(block_key first = first_block_key, block_key last = last_block_key) const noexcept {
        return iterator(root_cursor(), first, last);
    }
    [[nodiscard]] iterator end() const noexcept { return {}; }

    bool operator==(const ordered_table& other) const {
        return root_ == other.root_ || (summary().size == other.summary().size && std::ranges::equal(*this, other));
    }

  private:
    node_ptr root_;
};

} // namespace khaoz::worlddata
