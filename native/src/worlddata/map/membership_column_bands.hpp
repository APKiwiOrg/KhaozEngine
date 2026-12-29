#pragma once

#include "membership_point_kernel.hpp"

#include <algorithm>
#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

class membership_column_bands {
    struct band {
        std::size_t left, right, first, last_end, last_gap;
    };
    struct range {
        std::size_t start, end;
    };

  public:
    void reset(std::span<const membership_part> parts, std::span<const std::size_t> order) noexcept {
        parts_ = parts;
        order_ = order;
        bands_.clear();
        comparisons = peak_nodes_ = 0;
    }

    [[nodiscard]] std::size_t set(std::size_t root, std::size_t rank, bool present) {
        return set(root, {0, order_.size()}, rank, present);
    }

    [[nodiscard]] std::size_t merge(std::size_t a, std::size_t b) {
        if (a == no_space)
            return b;
        if (b == no_space || a == b)
            return a;
        const auto lhs = bands_[a], rhs = bands_[b];
        if (lhs.left == no_space && lhs.right == no_space)
            return a;
        const auto left = merge(lhs.left, rhs.left);
        const auto right = merge(lhs.right, rhs.right);
        return join(left, right);
    }

    template <typename Emit> void carve(const membership_part& part, std::size_t root, const Emit& emit) {
        auto cursor = part.lower;
        const membership_part* previous = nullptr;
        const auto advance = [&](const membership_part& cut) {
            if (!cut.upper)
                return false;
            cursor = *cut.upper;
            previous = &cut;
            return true;
        };
        const auto visit = [&](auto&& self, std::size_t current) -> bool {
            if (current == no_space)
                return true;
            const auto row = bands_[current];
            const auto& end = parts_[order_[row.last_end]];
            const auto& first = parts_[order_[row.first]];
            ++comparisons;
            if (end.upper && *end.upper <= cursor)
                return true;
            ++comparisons;
            if (part.upper && first.lower >= *part.upper)
                return true;
            ++comparisons;
            if (parts_[order_[row.last_gap]].lower <= cursor)
                return advance(end);
            if (row.left != no_space || row.right != no_space)
                return self(self, row.left) && self(self, row.right);
            emit(cursor, first.lower, previous, &first);
            return advance(first);
        };
        if (visit(visit, root) && (!part.upper || cursor < *part.upper))
            emit(cursor, part.upper, previous, nullptr);
    }

    std::size_t comparisons = 0;
    [[nodiscard]] std::size_t peak_nodes() const noexcept { return peak_nodes_; }
    [[nodiscard]] std::size_t reserved_nodes() const noexcept { return bands_.capacity(); }
    [[nodiscard]] std::size_t size() const noexcept { return bands_.size(); }
    void rewind(std::size_t size) { bands_.resize(size); }

  private:
    [[nodiscard]] std::size_t append(band row) {
        const auto rank = bands_.size();
        bands_.push_back(row);
        peak_nodes_ = std::max(peak_nodes_, bands_.size());
        return rank;
    }

    [[nodiscard]] std::size_t set(std::size_t root, range bounds, std::size_t rank, bool present) {
        const auto [start, end] = bounds;
        if (root == no_space && !present)
            return no_space;
        if (end - start == 1)
            return present && root == no_space ? append({no_space, no_space, rank, rank, rank})
                   : present                   ? root
                                               : no_space;
        const auto middle = start + (end - start) / 2;
        auto left = root == no_space ? no_space : bands_[root].left;
        auto right = root == no_space ? no_space : bands_[root].right;
        if (rank < middle) {
            const auto updated = set(left, {start, middle}, rank, present);
            return updated == left ? root : join(updated, right);
        }
        const auto updated = set(right, {middle, end}, rank, present);
        return updated == right ? root : join(left, updated);
    }

    [[nodiscard]] std::size_t join(std::size_t left, std::size_t right) {
        if (left == no_space && right == no_space)
            return no_space;
        if (left == no_space || right == no_space) {
            const auto only = bands_[left == no_space ? right : left];
            return append({left, right, only.first, only.last_end, only.last_gap});
        }
        const auto a = bands_[left], b = bands_[right];
        const auto left_end = parts_[order_[a.last_end]].upper;
        const auto right_end = parts_[order_[b.last_end]].upper;
        comparisons += 2;
        const auto end = !left_end || (right_end && *left_end >= *right_end) ? a.last_end : b.last_end;
        // Once the left band covers the rightmost gap of the right band, it covers every earlier right gap.
        const auto gap = !left_end || *left_end >= parts_[order_[b.last_gap]].lower ? a.last_gap : b.last_gap;
        return append({left, right, a.first, end, gap});
    }

    std::span<const membership_part> parts_;
    std::span<const std::size_t> order_;
    std::vector<band> bands_;
    std::size_t peak_nodes_ = 0;
};

} // namespace khaoz::worlddata::map
