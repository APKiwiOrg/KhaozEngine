#pragma once

#include "membership_space_index.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

inline constexpr std::size_t max_direct_cut_parts = 4;

enum class membership_cut : std::uint8_t { active, below, above };

/// Best two cuts from different owners let a part ignore subdivisions of its own owner.
class membership_point_cuts {
    struct summary {
        std::array<std::array<std::size_t, 2>, 3> cuts{{
            {no_space, no_space},
            {no_space, no_space},
            {no_space, no_space},
        }};
    };

    struct space_row {
        std::size_t space;
        std::size_t parent = no_space;
        std::size_t pending = 0;
        std::size_t target = no_space;
        summary descendants;
        bool linked = false;
    };

  public:
    static constexpr std::size_t bytes_per_space = sizeof(space_row) + sizeof(summary) + sizeof(std::size_t);

    void reserve(std::size_t spaces) {
        clear();
        ranks_.resize(spaces, no_space);
        rows_.reserve(spaces);
        targets_.reserve(spaces);
    }

    template <typename Part, typename Input, typename Height>
    [[nodiscard]] bool build(std::span<const Part> parts, const Input& input, Height height) {
        clear();
        std::size_t active_owner = no_space;
        bool different_active_owners = false;
        for (const auto& part : parts) {
            if (!(part.lower <= height && (!part.upper || height < *part.upper)))
                continue;
            if (active_owner == no_space)
                active_owner = part.owner;
            different_active_owners |= part.owner != active_owner;
            auto& row = rows_[get(occupied(part))];
            if (row.target == no_space) {
                row.target = targets_.size();
                targets_.emplace_back();
            }
        }
        if (active_owner == no_space)
            return true;

        const auto prefer = [&](membership_cut kind, std::size_t a, std::size_t b) {
            const auto& left = parts[a];
            const auto& right = parts[b];
            if (kind == membership_cut::below && left.upper != right.upper)
                return left.upper > right.upper;
            if (left.lower != right.lower)
                return left.lower < right.lower;
            if (occupied(left) != occupied(right))
                return input.before_space(occupied(left), occupied(right));
            return a < b;
        };
        const auto offer = [&](summary& into, membership_cut kind, std::size_t candidate) {
            if (candidate == no_space)
                return;
            auto& pair = into.cuts[static_cast<std::size_t>(kind)];
            auto& [best, next] = pair;
            if (best == no_space) {
                best = candidate;
            } else if (parts[best].owner == parts[candidate].owner) {
                if (prefer(kind, candidate, best))
                    best = candidate;
            } else if (prefer(kind, candidate, best)) {
                next = best;
                best = candidate;
            } else if (next == no_space || prefer(kind, candidate, next)) {
                next = candidate;
            }
        };
        const auto merge = [&](summary& into, const summary& from) {
            for (const auto kind : {membership_cut::active, membership_cut::below, membership_cut::above})
                for (const auto candidate : from.cuts[static_cast<std::size_t>(kind)])
                    offer(into, kind, candidate);
        };
        for (std::size_t part = 0; part < parts.size(); ++part) {
            const auto& child = parts[part];
            if (!different_active_owners && child.owner == active_owner)
                continue;
            auto space = occupied(child);
            if (!input.cut_path_valid(space))
                return false;
            space = input.cut_parent(space);
            if (space == no_space)
                continue;
            const auto parent = get(space);
            if (!link(parent, input))
                return false;
            const auto kind = child.lower > height                    ? membership_cut::above
                              : child.upper && *child.upper <= height ? membership_cut::below
                                                                      : membership_cut::active;
            offer(rows_[parent].descendants, kind, part);
        }
        for (std::size_t row = 0; row < rows_.size(); ++row) {
            for (auto current = row; current != no_space && rows_[current].pending == 0;) {
                auto& leaf = rows_[current];
                leaf.pending = no_space;
                if (leaf.linked) {
                    const auto target = ranks_[input.cut_owner(leaf.space)];
                    if (target != no_space && rows_[target].target != no_space)
                        merge(targets_[rows_[target].target], leaf.descendants);
                }
                current = leaf.parent;
                if (current != no_space) {
                    merge(rows_[current].descendants, leaf.descendants);
                    --rows_[current].pending;
                }
            }
        }
        return true;
    }

    template <typename Part>
    [[nodiscard]] const Part* choose(membership_cut kind, const Part& part, std::span<const Part> all) const noexcept {
        const auto target = rows_[ranks_[occupied(part)]].target;
        const auto pair = targets_[target].cuts[static_cast<std::size_t>(kind)];
        for (const auto index : pair)
            if (index != no_space && all[index].owner != part.owner)
                return &all[index];
        return nullptr;
    }

  private:
    template <typename Part> [[nodiscard]] static std::size_t occupied(const Part& part) noexcept {
        return part.occupied == no_space ? part.space : part.occupied;
    }

    void clear() noexcept {
        for (const auto& row : rows_)
            ranks_[row.space] = no_space;
        rows_.clear();
        targets_.clear();
    }

    [[nodiscard]] std::size_t get(std::size_t space) {
        if (ranks_[space] == no_space) {
            const auto rank = rows_.size();
            rows_.push_back(space_row{space, no_space, 0, no_space, {}, false});
            ranks_[space] = rank;
        }
        return ranks_[space];
    }

    template <typename Input> [[nodiscard]] bool link(std::size_t rank, const Input& input) {
        while (rank != no_space && !rows_[rank].linked) {
            const auto space = rows_[rank].space;
            if (!input.cut_path_valid(space))
                return false;
            const auto ancestor = input.cut_parent(space);
            const auto parent = ancestor == no_space ? no_space : get(ancestor);
            rows_[rank].linked = true;
            rows_[rank].parent = parent;
            if (parent != no_space)
                ++rows_[parent].pending;
            rank = parent;
        }
        return true;
    }

    std::vector<std::size_t> ranks_;
    std::vector<space_row> rows_;
    std::vector<summary> targets_;
};

} // namespace khaoz::worlddata::map
