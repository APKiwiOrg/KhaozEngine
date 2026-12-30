#pragma once

#include "membership_space_index.hpp"

#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

class membership_cut_tree {
  public:
    struct position {
        std::size_t first = no_space;
        std::size_t end = no_space;
        bool broken = false;
    };

    void build(std::span<const membership_space> spaces) {
        const auto count = spaces.size();
        spaces_ = spaces;
        positions_.assign(count, {});
        children_.assign(count, no_space);
        siblings_.assign(count, no_space);
        order_.clear();
        std::size_t root = no_space;
        order_.reserve(count);
        for (std::size_t i = count; i != 0;) {
            const auto row = --i;
            if (!spaces[row].parent_valid || spaces[row].owner == no_space)
                continue;
            const auto parent = cut_parent(row);
            auto& first = parent == no_space ? root : children_[parent];
            siblings_[row] = first;
            first = row;
            if (parent == no_space)
                positions_[row].broken = spaces[row].parent != no_space;
        }
        for (auto row = root; row != no_space;) {
            positions_[row].first = order_.size();
            order_.push_back(row);
            if (children_[row] != no_space) {
                positions_[children_[row]].broken = positions_[row].broken;
                row = children_[row];
                continue;
            }
            while (row != no_space) {
                positions_[row].end = order_.size();
                const auto parent = cut_parent(row);
                if (siblings_[row] != no_space) {
                    if (parent != no_space)
                        positions_[siblings_[row]].broken = positions_[row].broken;
                    row = siblings_[row];
                    break;
                }
                row = parent;
            }
        }
    }

    [[nodiscard]] std::size_t cut_parent(std::size_t row) const noexcept {
        const auto parent = spaces_[row].parent;
        return parent != no_space && spaces_[parent].owner != no_space ? parent : no_space;
    }

    [[nodiscard]] std::size_t attachment(std::size_t occupied) const noexcept {
        return occupied != no_space && spaces_[occupied].parent_valid ? cut_parent(occupied) : no_space;
    }

    [[nodiscard]] bool must_check(std::size_t occupied, std::size_t attached) const noexcept {
        return attached != no_space
                   ? positions_[attached].broken
                   : occupied == no_space || !spaces_[occupied].parent_valid || spaces_[occupied].parent != no_space;
    }

    [[nodiscard]] std::span<const std::size_t> order() const noexcept { return order_; }
    [[nodiscard]] const position& operator[](std::size_t row) const noexcept { return positions_[row]; }
    [[nodiscard]] auto spaces() const noexcept { return spaces_; }

  private:
    std::span<const membership_space> spaces_;
    std::vector<std::size_t> order_, children_, siblings_;
    std::vector<position> positions_;
};

} // namespace khaoz::worlddata::map
