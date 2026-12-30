#pragma once

#include "membership_cut_tree.hpp"

#include <algorithm>
#include <cstddef>
#include <vector>

namespace khaoz::worlddata::map {

class membership_cut_refusals {
  public:
    struct cut_target {
        std::size_t rank, except_owner;
    };
    struct part_rank {
        std::size_t rank = no_space;
        std::size_t owner = no_space;
    };

  private:
    struct earliest {
        part_rank first, second;

        void add(part_rank candidate) noexcept {
            if (candidate.rank == no_space)
                return;
            if (first.owner == candidate.owner) {
                if (candidate.rank < first.rank)
                    first = candidate;
            } else if (candidate.rank < first.rank) {
                second = first;
                first = candidate;
            } else if (candidate.rank < second.rank) {
                second = candidate;
            }
        }

        [[nodiscard]] std::size_t excluding(std::size_t owner) const noexcept {
            return first.owner == owner ? second.rank : first.rank;
        }
    };
    struct range {
        std::size_t first, end;
    };

  public:
    explicit membership_cut_refusals(const membership_cut_tree& tree)
        : leaves_(tree.order().size() + 1), ranks_(2 * leaves_), covered_(tree.spaces().size()) {}

    void add(const membership_cut_tree& tree, std::size_t attached, part_rank cut) {
        const auto row = attached == no_space ? leaves_ - 1 : tree[attached].first;
        ranks_[leaves_ + row].add(cut);
    }

    void finish(const membership_cut_tree& tree) {
        for (std::size_t i = leaves_; i > 1;) {
            --i;
            ranks_[i] = ranks_[2 * i];
            ranks_[i].add(ranks_[2 * i + 1].first);
            ranks_[i].add(ranks_[2 * i + 1].second);
        }
        // A matching owner already covers any nested alias with the same owner.
        for (const auto row : tree.order()) {
            const auto place = tree[row];
            if (!place.broken)
                continue;
            auto& ranges = covered_[tree.spaces()[row].owner];
            if (ranges.empty() || ranges.back().end <= place.first)
                ranges.push_back({place.first, place.end});
        }
    }

    [[nodiscard]] std::size_t first_unmatched(cut_target target) const noexcept {
        const auto [rank, except_owner] = target;
        std::size_t first = no_space;
        const auto search = [&](std::size_t from, std::size_t to) noexcept {
            from += leaves_;
            to += leaves_;
            for (; from < to; from /= 2, to /= 2) {
                if (from % 2 != 0)
                    first = std::min(first, ranks_[from++].excluding(except_owner));
                if (to % 2 != 0)
                    first = std::min(first, ranks_[--to].excluding(except_owner));
            }
        };
        std::size_t start = 0;
        if (rank != no_space)
            for (const auto& [first_covered, end] : covered_[rank]) {
                search(start, first_covered);
                start = end;
            }
        search(start, leaves_);
        return first;
    }

  private:
    std::size_t leaves_;
    std::vector<earliest> ranks_;
    std::vector<std::vector<range>> covered_;
};

} // namespace khaoz::worlddata::map
