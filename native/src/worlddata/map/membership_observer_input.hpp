#pragma once

#include "membership_observer.hpp"

#include <cstddef>
#include <optional>
#include <utility>

namespace khaoz::worlddata::map {

class membership_observer_input {
  public:
    membership_observer_input(const fp::FpScope& fp, const membership_observer& observer, exact_point point) noexcept;

    [[nodiscard]] membership_status status() const noexcept { return status_; }
    [[nodiscard]] std::size_t portal_count() const noexcept;
    [[nodiscard]] std::size_t candidate_count() const noexcept;
    [[nodiscard]] std::size_t prism_count() const noexcept;
    [[nodiscard]] std::size_t max_depth() const noexcept;
    [[nodiscard]] bool prune_ancestors() const noexcept;

    [[nodiscard]] std::optional<membership_part> portal(std::size_t index);
    [[nodiscard]] std::optional<membership_part> candidate(std::size_t index);
    [[nodiscard]] membership_status validate_prism(std::size_t) const noexcept { return membership_status::resolved; }
    [[nodiscard]] std::size_t prism_owner(std::size_t index) const noexcept;
    [[nodiscard]] std::size_t prism_parent(std::size_t index) const noexcept;
    [[nodiscard]] bool prism_contains(std::size_t index) const noexcept;
    [[nodiscard]] std::pair<exact_value, exact_value> prism_heights(std::size_t index) const noexcept;
    [[nodiscard]] membership_part child(std::size_t prism, std::size_t parent, const membership_part& root,
                                        exact_value low, exact_value high, bool parent_low,
                                        bool parent_high) const noexcept;
    [[nodiscard]] int direction(const membership_part& part, bool upper) const noexcept;
    [[nodiscard]] bool ancestor(std::size_t ancestor, std::size_t child) const noexcept;
    [[nodiscard]] bool before_space(std::size_t a, std::size_t b) const noexcept { return a < b; }
    [[nodiscard]] bool cut_lineage_valid(std::size_t space) const noexcept { return spaces_[space].parent_valid; }
    [[nodiscard]] auto cut_spaces() const noexcept { return spaces_.spaces(); }
    [[nodiscard]] std::size_t cut_parent(std::size_t space) const noexcept { return parent(space); }
    [[nodiscard]] std::size_t cut_owner(std::size_t space) const noexcept { return owner(space); }
    // The preflight refused every parent cycle and broken link.
    static void require_lineage(std::size_t) noexcept {}
    [[nodiscard]] std::size_t parent(std::size_t space) const noexcept;
    [[nodiscard]] std::size_t owner(std::size_t space) const noexcept;
    [[nodiscard]] std::size_t target(std::size_t space) const noexcept;
    [[nodiscard]] static membership_part carve(membership_part part, exact_value lower,
                                               std::optional<exact_value> upper, const membership_part*,
                                               const membership_part*) noexcept;

  private:
    [[nodiscard]] exact_status height(const membership_bound_plan& bound, std::optional<exact_value>& result) const;
    [[nodiscard]] std::optional<space_legacy_tag> legacy_tag(const membership_bound_plan& bound) const noexcept;

    const fp::FpScope& fp_;
    const membership_observer& observer_;
    const membership_prepared_view& scene_;
    const membership_space_index& spaces_;
    exact_xz point_;
    exact_value y_;
    membership_status status_ = membership_status::resolved;
};

} // namespace khaoz::worlddata::map
