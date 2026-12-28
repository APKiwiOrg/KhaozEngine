#pragma once

#include "membership_space_index.hpp"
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
    membership_point_work(std::size_t parts, std::size_t prisms, bool grows = false)
        : raw(parts), included(parts), cuts(parts), visits(prisms), removed(parts), grows_(grows) {}

    /// Makes room for one question, keeping what an earlier one needed.
    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
    void reserve(std::size_t parts, std::size_t prisms) {
        if (parts > part_capacity())
            resize(parts);
        visits.resize(prisms);
    }

    [[nodiscard]] bool grow() {
        if (!grows_)
            return false;
        resize(std::max<std::size_t>(1, part_capacity() * 2));
        return true;
    }

    [[nodiscard]] static constexpr std::size_t bytes_per_part() noexcept {
        return 2 * sizeof(membership_part) + sizeof(std::size_t) + sizeof(std::uint8_t);
    }

    std::vector<membership_part> raw;
    std::vector<membership_part> included;
    std::vector<std::size_t> cuts;
    std::vector<std::uint8_t> visits;
    std::vector<std::uint8_t> removed;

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
        included_ = 0;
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
        for (std::size_t i = 0; i < raw_; ++i) {
            const auto& part = work_.raw[i];
            if (!membership_contains(part, y))
                continue;
            auto selected = nested ? carve(part, y) : std::optional{part};
            if (selected)
                include(*selected);
        }
        auto answers = std::span{work_.included}.first(included_);
        auto removed = std::span{work_.removed}.first(included_);
        std::ranges::fill(removed, 0);
        if (input_.prune_ancestors())
            for (const auto& part : answers) {
                input_.require_lineage(part.space);
                auto parent = input_.parent(part.space);
                while (parent != no_space) {
                    const auto owner = input_.owner(parent);
                    for (std::size_t i = 0; i < answers.size(); ++i)
                        if (answers[i].owner == owner)
                            removed[i] = 1;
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

    [[nodiscard]] membership_status column() {
        raw_ = 0;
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

    [[nodiscard]] bool add(const membership_part& part) {
        if (raw_ == work_.raw.size() && !work_.grow()) {
            status_ = membership_status::capacity_exceeded;
            return false;
        }
        work_.raw[raw_++] = part;
        return true;
    }

    void include(const membership_part& selected) noexcept {
        const auto included = std::span{work_.included}.first(included_);
        if (std::ranges::none_of(included, [&](const auto& row) { return row.owner == selected.owner; }))
            work_.included[included_++] = selected;
    }

    [[nodiscard]] std::optional<membership_part> carve(const membership_part& part, exact_value y) {
        std::size_t count = 0;
        for (std::size_t i = 0; i < raw_; ++i) {
            const auto& child = work_.raw[i];
            if (child.owner == part.owner || !input_.ancestor(occupied_space(part), occupied_space(child)))
                continue;
            auto next = count;
            while (next != 0 && before(child, work_.raw[work_.cuts[next - 1]])) {
                work_.cuts[next] = work_.cuts[next - 1];
                --next;
            }
            work_.cuts[next] = i;
            ++count;
        }
        exact_value floor = part.lower;
        auto ceiling = part.upper;
        const membership_part* low_cut = nullptr;
        const membership_part* high_cut = nullptr;
        for (const auto i : std::span{work_.cuts}.first(count)) {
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
            if (!add(input_.child(prism, i, part, lower, upper, parent_low, parent_high)))
                return false;
        }
        if (!parent_found)
            status_ = membership_status::missing_geometry;
        return parent_found;
    }

    Input& input_;
    membership_point_work& work_;
    std::size_t raw_ = 0;
    std::size_t included_ = 0;
    std::optional<stopped_prism> stopped_;
    membership_status status_ = membership_status::outside;
};

} // namespace khaoz::worlddata::map
