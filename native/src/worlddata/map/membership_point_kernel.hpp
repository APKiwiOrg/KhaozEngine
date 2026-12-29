#pragma once

#include "membership_point_cuts.hpp"
#include "membership_space_index.hpp"
#include "membership_work_limit.hpp"
#include "space_lower_cell.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {

struct membership_boundary_source {
    std::size_t cell = no_space;
    std::size_t opening = no_space;
};

struct membership_part {
    std::size_t space;
    std::size_t owner;
    exact_value lower;
    std::optional<exact_value> upper;
    membership_boundary_source lower_source;
    membership_boundary_source upper_source;
    std::size_t parent = no_space;
    std::size_t prism = no_space;
    std::optional<space_legacy_tag> compatibility;
    std::size_t occupied = no_space;
    std::size_t provenance = no_space;
};

struct membership_selection {
    membership_status status = membership_status::outside;
    std::optional<membership_part> part;
};

class membership_point_work {
  public:
    /// A prepared view knows the room its parts need. A cold question starts from its candidates and grows.
    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
    membership_point_work(std::size_t parts, std::size_t prisms, std::size_t spaces, bool grows = false)
        : raw(parts), included(parts), cuts(parts), visits(prisms), removed(parts), walked_(spaces), grows_(grows) {
        if (prisms != 0 && part_capacity() > max_direct_cut_parts)
            point_cuts.reserve(spaces);
    }

    /// Makes room for one question, keeping what an earlier one needed.
    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
    void reserve(std::size_t parts, std::size_t prisms, std::size_t spaces) {
        if (parts > part_capacity())
            resize(parts);
        visits.resize(prisms);
        walked_.resize(spaces);
        if (prisms != 0 && part_capacity() > max_direct_cut_parts)
            point_cuts.reserve(spaces);
    }

    /// Forgets which parents the last question has walked.
    void begin_walk() noexcept {
        ++walk_;
        parents = 0;
    }
    /// Whether this question meets the parent for the first time. Everything above one that it has met is met as well.
    [[nodiscard]] bool meet_parent(std::size_t space) noexcept {
        ++parents;
        return std::exchange(walked_[space], walk_) != walk_;
    }

    [[nodiscard]] bool grow() {
        if (!grows_ || part_capacity() >= max_membership_parts)
            return false;
        const auto current = part_capacity();
        const auto next = std::clamp(current * 2, std::size_t{1}, max_membership_parts);
        if (!visits.empty() && current <= max_direct_cut_parts && next > max_direct_cut_parts)
            point_cuts.reserve(walked_.size());
        resize(next);
        return true;
    }

    std::vector<membership_part> raw;
    std::vector<membership_part> included;
    std::vector<std::size_t> cuts;
    std::vector<std::uint8_t> visits;
    std::vector<std::uint8_t> removed;
    membership_point_cuts point_cuts;
    /// The comparisons that ordered cuts and owners, by which a test tells an order from a scan.
    std::size_t comparisons = 0;
    /// The parents that the last question looked at.
    std::size_t parents = 0;

  private:
    [[nodiscard]] std::size_t part_capacity() const noexcept {
        return std::min({raw.size(), included.size(), cuts.size(), removed.size()});
    }

    void resize(std::size_t parts) {
        raw.reserve(parts);
        included.reserve(parts);
        cuts.reserve(parts);
        removed.reserve(parts);
        raw.resize(parts);
        included.resize(parts);
        cuts.resize(parts);
        removed.resize(parts);
    }

    std::vector<std::uint64_t> walked_;
    std::uint64_t walk_ = 0;
    bool grows_;
};

[[nodiscard]] inline bool membership_contains(const membership_part& part, exact_value y) noexcept {
    return part.lower <= y && (!part.upper || y < *part.upper);
}

/// The prism and depth at which the parents of the prisms ran too deep or round.
struct stopped_prism {
    std::size_t prism;
    std::size_t depth;
};

template <typename Input> class membership_point_kernel {
  public:
    membership_point_kernel(Input& input, membership_point_work& work) noexcept : input_(input), work_(work) {}

    [[nodiscard]] membership_selection query(exact_value y) {
        raw_ = 0;
        preceding_column_parts_ = 0;
        included_ = 0;
        work_.comparisons = 0;
        status_ = membership_status::outside;
        std::ranges::fill(work_.visits, 0);
        for (std::size_t i = 0; i < input_.portal_count(); ++i) {
            const auto band = input_.portal(i);
            if (input_.status() != membership_status::resolved)
                return {input_.status(), {}};
            if (band && membership_contains(*band, y))
                return {membership_status::resolved, band};
        }
        const bool nested = input_.prism_count() != 0;
        if (!build_raw(y))
            return {status_, {}};
        const bool indexed_cuts = nested && raw_ > max_direct_cut_parts;
        if (indexed_cuts)
            work_.point_cuts.build(raw_parts(), input_, y);
        for (std::size_t i = 0; i < raw_; ++i) {
            const auto& part = work_.raw[i];
            if (!membership_contains(part, y))
                continue;
            auto selected = std::optional{part};
            if (nested)
                selected = indexed_cuts ? carve_indexed(part) : carve_pairwise(part, y);
            if (selected)
                work_.included[included_++] = *selected;
        }
        const auto answers = std::span{work_.included}.first(included_);
        const auto removed = std::span{work_.removed}.first(included_);
        const auto by_owner = order_by_owner(answers, removed);
        work_.begin_walk();
        if (input_.prune_ancestors())
            for (std::size_t i = 0; i < answers.size(); ++i) {
                if (removed[i] == repeated_owner)
                    continue;
                input_.require_lineage(answers[i].space);
                auto parent = input_.parent(answers[i].space);
                while (parent != no_space && work_.meet_parent(parent)) {
                    const auto owner = input_.owner(parent);
                    const auto first = std::ranges::lower_bound(by_owner, owner, {}, [&](std::size_t rank) {
                        ++work_.comparisons;
                        return answers[rank].owner;
                    });
                    if (first != by_owner.end() && answers[*first].owner == owner)
                        removed[*first] = 1;
                    parent = input_.parent(parent);
                }
            }
        std::optional<membership_part> found;
        for (std::size_t i = 0; i < answers.size(); ++i) {
            if (removed[i] != 0)
                continue;
            if (found)
                return {membership_status::ambiguous, {}};
            found = answers[i];
        }
        return {found ? membership_status::resolved : membership_status::outside, found};
    }

    [[nodiscard]] membership_status column(std::size_t preceding_column_parts = 0) {
        raw_ = 0;
        preceding_column_parts_ = input_.prism_count() == 0 ? preceding_column_parts : 0;
        status_ = membership_status::outside;
        stopped_.reset();
        std::ranges::fill(work_.visits, 0);
        return build_raw(std::nullopt) ? membership_status::resolved : status_;
    }

    [[nodiscard]] const std::optional<stopped_prism>& stopped() const noexcept { return stopped_; }

    template <typename Visit> void for_each_surviving(Visit visit) const {
        for (std::size_t i = 0; i < included_; ++i)
            if (work_.removed[i] == 0)
                visit(work_.included[i]);
    }

    [[nodiscard]] std::span<const membership_part> raw_parts() const noexcept {
        return std::span{work_.raw}.first(raw_);
    }

  private:
    [[nodiscard]] bool build_raw(std::optional<exact_value> y) {
        const bool nested = input_.prism_count() != 0;
        for (std::size_t i = 0; i < input_.candidate_count(); ++i) {
            const auto part = input_.candidate(i);
            if (input_.status() != membership_status::resolved) {
                status_ = input_.status();
                return false;
            }
            if (!part)
                continue;
            const bool active =
                nested || !y ? !part->upper || part->lower < *part->upper : membership_contains(*part, *y);
            if (active && !add(*part))
                return false;
        }
        for (std::size_t i = 0; i < input_.prism_count(); ++i)
            if (!add_prism(i, 0))
                return false;
        return true;
    }

    [[nodiscard]] static std::size_t occupied_space(const membership_part& value) noexcept {
        return value.occupied == no_space ? value.space : value.occupied;
    }

    [[nodiscard]] bool before(const membership_part& a, const membership_part& b) const noexcept {
        return a.lower < b.lower || (a.lower == b.lower && input_.before_space(occupied_space(a), occupied_space(b)));
    }

    [[nodiscard]] bool ensure_raw_capacity() {
        check_membership_part(preceding_column_parts_ + raw_);
        if (raw_ == work_.raw.size() && !work_.grow()) {
            status_ = membership_status::capacity_exceeded;
            return false;
        }
        return true;
    }

    [[nodiscard]] bool add(const membership_part& part) {
        if (!ensure_raw_capacity())
            return false;
        work_.raw[raw_++] = part;
        return true;
    }

    static constexpr std::uint8_t repeated_owner = 2;

    /// The ranks of the answers by owner. Only the first answer of an owner counts, the others are marked as repeated.
    [[nodiscard]] std::span<const std::size_t> order_by_owner(std::span<const membership_part> answers,
                                                              std::span<std::uint8_t> removed) noexcept {
        const auto ranks = std::span{work_.cuts}.first(answers.size());
        for (std::size_t i = 0; i < ranks.size(); ++i)
            ranks[i] = i;
        std::ranges::sort(ranks, [&](std::size_t a, std::size_t b) {
            ++work_.comparisons;
            return answers[a].owner != answers[b].owner ? answers[a].owner < answers[b].owner : a < b;
        });
        std::ranges::fill(removed, 0);
        for (std::size_t i = 1; i < ranks.size(); ++i)
            if (answers[ranks[i]].owner == answers[ranks[i - 1]].owner)
                removed[ranks[i]] = repeated_owner;
        return ranks;
    }

    [[nodiscard]] std::optional<membership_part> carve_indexed(const membership_part& part) {
        const auto raw = raw_parts();
        const auto& index = work_.point_cuts;
        index.check_refusal(part, raw, input_);
        if (index.choose(membership_cut::active, part, raw) != nullptr)
            return std::nullopt;
        const auto* floor = index.choose(membership_cut::below, part, raw);
        auto lower = part.lower;
        if (floor != nullptr) {
            if (floor->upper && *floor->upper > lower)
                lower = *floor->upper;
            else
                floor = nullptr;
        }
        const auto* ceiling = index.choose(membership_cut::above, part, raw);
        if (ceiling != nullptr && part.upper && ceiling->lower >= *part.upper)
            ceiling = nullptr;
        return input_.carve(part, lower, ceiling != nullptr ? std::optional{ceiling->lower} : part.upper, floor,
                            ceiling);
    }

    [[nodiscard]] std::optional<membership_part> carve_pairwise(const membership_part& part, exact_value y) {
        std::size_t count = 0;
        if (raw_ > max_direct_cut_parts)
            work_.comparisons += raw_;
        for (std::size_t i = 0; i < raw_; ++i) {
            const auto& child = work_.raw[i];
            if (child.owner == part.owner || !input_.ancestor(occupied_space(part), occupied_space(child)))
                continue;
            work_.cuts[count++] = i;
        }
        const auto cuts = std::span{work_.cuts}.first(count);
        std::ranges::sort(cuts, [&](std::size_t a, std::size_t b) {
            ++work_.comparisons;
            if (before(work_.raw[a], work_.raw[b]))
                return true;
            return !before(work_.raw[b], work_.raw[a]) && a < b;
        });
        exact_value floor = part.lower;
        auto ceiling = part.upper;
        const membership_part* low_cut = nullptr;
        const membership_part* high_cut = nullptr;
        for (const auto i : cuts) {
            const auto& cut = work_.raw[i];
            if (cut.upper && *cut.upper <= floor)
                continue;
            if (ceiling && cut.lower >= *ceiling)
                break;
            if (cut.lower > y) {
                high_cut = &cut;
                ceiling = cut.lower;
                break;
            }
            if (!cut.upper || y < *cut.upper)
                return std::nullopt;
            low_cut = &cut;
            floor = *cut.upper;
        }
        return input_.carve(part, floor, ceiling, low_cut, high_cut);
    }

    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
    [[nodiscard]] bool add_prism(std::size_t prism, std::size_t depth) {
        auto& visit = work_.visits[prism];
        if (visit == 2)
            return true;
        if (depth > input_.max_depth()) {
            status_ = membership_status::capacity_exceeded;
            stopped_ = {prism, depth};
            return false;
        }
        if (visit == 1) {
            status_ = membership_status::invalid;
            stopped_ = {prism, depth};
            return false;
        }
        visit = 1;
        if (const auto status = input_.validate_prism(prism); status != membership_status::resolved) {
            status_ = status;
            return false;
        }
        const auto parent = input_.prism_parent(prism);
        for (std::size_t i = 0; i < input_.prism_count(); ++i)
            if (input_.prism_owner(i) == parent && !add_prism(i, depth + 1))
                return false;
        if (input_.prism_contains(prism) && !clip_prism(prism, parent))
            return false;
        visit = 2;
        return true;
    }

    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
    [[nodiscard]] bool clip_prism(std::size_t prism, std::size_t parent) {
        bool parent_found = false;
        const auto count = raw_;
        for (std::size_t i = 0; i < count; ++i) {
            const auto& part = work_.raw[i];
            if (part.owner != parent)
                continue;
            parent_found = true;
            const auto [low, high] = input_.prism_heights(prism);
            const auto lower = std::max(part.lower, low);
            const auto upper = part.upper ? std::min(*part.upper, high) : high;
            if (lower >= upper)
                continue;
            const bool parent_low = part.lower > low || (part.lower == low && input_.direction(part, false) >= 0);
            const bool parent_high =
                part.upper && (*part.upper < high || (*part.upper == high && input_.direction(part, true) <= 0));
            if (!ensure_raw_capacity())
                return false;
            work_.raw[raw_++] = input_.child(prism, i, work_.raw[i], lower, upper, parent_low, parent_high);
        }
        if (!parent_found)
            status_ = membership_status::missing_geometry;
        return parent_found;
    }

    Input& input_;
    membership_point_work& work_;
    std::size_t raw_ = 0;
    std::size_t preceding_column_parts_ = 0;
    std::size_t included_ = 0;
    std::optional<stopped_prism> stopped_;
    membership_status status_ = membership_status::outside;
};

} // namespace khaoz::worlddata::map
