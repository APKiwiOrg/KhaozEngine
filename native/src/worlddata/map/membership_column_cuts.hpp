#pragma once

#include "membership_column_bands.hpp"
#include "membership_cut_refusals.hpp"

#include <algorithm>
#include <cstddef>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

class membership_column_cuts {
    struct filtered_target {
        std::size_t owner = no_space;
        std::size_t root = no_space;
    };

  public:
    void build(std::span<const membership_space> spaces, std::span<const membership_part> parts) {
        tree_.build(spaces);
        parts_ = parts;
        order_.resize(parts.size());
        bands_.reset(parts, order_);
        targets_.assign(spaces.size(), no_space);
        descendants_.assign(spaces.size(), no_space);
        filtered_.assign(spaces.size(), {});
        by_owner_.resize(spaces.size());
        for (auto& ranks : by_owner_)
            ranks.clear();
        refusals_.reset();
        ordering_ = 0;
        for (std::size_t i = 0; i < order_.size(); ++i)
            order_[i] = i;
        std::ranges::sort(order_, [&](std::size_t a, std::size_t b) {
            ++ordering_;
            const auto& lhs = parts[a];
            const auto& rhs = parts[b];
            if (lhs.lower != rhs.lower)
                return lhs.lower < rhs.lower;
            return lhs.occupied != rhs.occupied ? lhs.occupied < rhs.occupied : a < b;
        });
        for (std::size_t rank = 0; rank < order_.size(); ++rank) {
            const auto index = order_[rank];
            const auto& part = parts[index];
            const auto attached = tree_.attachment(part.occupied);
            if (tree_.must_check(part.occupied, attached)) {
                if (!refusals_)
                    refusals_.emplace(tree_);
                refusals_->add(tree_, attached, {index, part.owner});
            }
            if (attached != no_space) {
                descendants_[attached] = bands_.set(descendants_[attached], rank, true);
                by_owner_[part.owner].push_back(rank);
            }
        }
        auto order = tree_.order();
        for (auto next = order.rbegin(); next != order.rend(); ++next) {
            const auto row = *next;
            const auto owner = spaces[row].owner;
            targets_[owner] = bands_.merge(targets_[owner], descendants_[row]);
            const auto parent = tree_.cut_parent(row);
            if (parent != no_space)
                descendants_[parent] = bands_.merge(descendants_[parent], descendants_[row]);
        }
        if (refusals_)
            refusals_->finish(tree_);
    }

    template <typename Input, typename Emit>
    void carve(const Input& input, const membership_part& part, const Emit& emit) {
        if (refusals_) {
            const auto failed = refusals_->first_unmatched({part.occupied, part.owner});
            if (failed != no_space)
                static_cast<void>(input.ancestor(part.occupied, parts_[failed].occupied));
        }
        std::size_t root = no_space;
        if (part.occupied != no_space) {
            auto& entry = filtered_[part.occupied];
            if (entry.owner != part.owner) {
                entry = {part.owner, targets_[part.occupied]};
                for (const auto rank : by_owner_[part.owner])
                    entry.root = bands_.set(entry.root, rank, false);
            }
            root = entry.root;
        }
        bands_.carve(part, root, emit);
    }

    [[nodiscard]] std::size_t comparisons() const noexcept { return ordering_ + bands_.comparisons; }

  private:
    membership_cut_tree tree_;
    std::span<const membership_part> parts_;
    std::vector<std::size_t> order_;
    membership_column_bands bands_;
    std::vector<std::size_t> targets_, descendants_;
    std::vector<std::vector<std::size_t>> by_owner_;
    std::optional<membership_cut_refusals> refusals_;
    std::vector<filtered_target> filtered_;
    std::size_t ordering_ = 0;
};

} // namespace khaoz::worlddata::map
