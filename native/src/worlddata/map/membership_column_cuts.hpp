#pragma once

#include "membership_column_bands.hpp"
#include "membership_cut_refusals.hpp"

#include <algorithm>
#include <cstddef>
#include <optional>
#include <span>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {

class membership_column_cuts {
  public:
    void build(std::span<const membership_space> spaces, std::span<const membership_part> parts) {
        tree_.build(spaces);
        parts_ = parts;
        order_.resize(parts.size());
        bands_.reset(parts, order_);
        descendants_.assign(spaces.size(), no_space);
        first_.assign(spaces.size(), no_space);
        next_.resize(spaces.size());
        ends_.assign(spaces.size(), 0);
        owned_.assign(spaces.size(), no_space);
        next_owned_.resize(parts.size());
        active_row_ = active_owner_ = active_target_ = no_space;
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
                next_owned_[rank] = std::exchange(owned_[part.owner], rank);
            }
        }
        auto order = tree_.order();
        for (auto next = order.rbegin(); next != order.rend(); ++next) {
            const auto row = *next;
            const auto parent = tree_.cut_parent(row);
            if (parent != no_space)
                descendants_[parent] = bands_.merge(descendants_[parent], descendants_[row]);
        }
        permanent_nodes_ = bands_.size();
        for (const auto row : order) {
            const auto owner = spaces[row].owner;
            // An outer alias contributes the cuts of every nested alias with the same owner.
            if (tree_[row].first < ends_[owner])
                continue;
            ends_[owner] = tree_[row].end;
            if (descendants_[row] != no_space)
                next_[row] = std::exchange(first_[owner], row);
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
        if (part.occupied != active_row_ || part.owner != active_owner_) {
            bands_.rewind(permanent_nodes_);
            active_target_ = no_space;
            if (part.occupied != no_space) {
                for (auto source = first_[part.occupied]; source != no_space; source = next_[source])
                    active_target_ = bands_.merge(active_target_, descendants_[source]);
                if (active_target_ != no_space)
                    for (auto rank = owned_[part.owner]; rank != no_space; rank = next_owned_[rank])
                        active_target_ = bands_.set(active_target_, rank, false);
            }
            active_row_ = part.occupied;
            active_owner_ = part.owner;
        }
        bands_.carve(part, active_target_, emit);
    }

    [[nodiscard]] std::size_t comparisons() const noexcept { return ordering_ + bands_.comparisons; }
    [[nodiscard]] std::size_t peak_nodes() const noexcept { return bands_.peak_nodes(); }
    [[nodiscard]] std::size_t reserved_nodes() const noexcept { return bands_.reserved_nodes(); }

  private:
    membership_cut_tree tree_;
    std::span<const membership_part> parts_;
    std::vector<std::size_t> order_;
    membership_column_bands bands_;
    std::vector<std::size_t> descendants_, first_, next_, ends_, owned_, next_owned_;
    std::optional<membership_cut_refusals> refusals_;
    std::size_t permanent_nodes_ = 0;
    std::size_t active_row_ = no_space, active_owner_ = no_space, active_target_ = no_space;
    std::size_t ordering_ = 0;
};

} // namespace khaoz::worlddata::map
