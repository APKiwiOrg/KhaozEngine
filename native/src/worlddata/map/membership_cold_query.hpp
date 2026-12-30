#pragma once

#include "membership_cold_scratch.hpp"

#include <cstddef>
#include <span>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {

class membership_cold_column {
  public:
    membership_cold_column() = default;
    membership_cold_column(const membership_cold_column&) = default;
    membership_cold_column& operator=(const membership_cold_column&) = default;

    membership_cold_column(membership_cold_column&& other) noexcept
        : rows_(std::move(other.rows_)), used_(std::exchange(other.used_, 0)) {}
    membership_cold_column& operator=(membership_cold_column&& other) noexcept {
        if (this != &other) {
            rows_ = std::move(other.rows_);
            used_ = std::exchange(other.used_, 0);
        }
        return *this;
    }

    [[nodiscard]] std::size_t size() const noexcept { return used_; }
    [[nodiscard]] bool empty() const noexcept { return used_ == 0; }
    [[nodiscard]] auto begin() const noexcept { return parts().begin(); }
    [[nodiscard]] auto end() const noexcept { return parts().end(); }
    [[nodiscard]] const membership_occupied_part& operator[](std::size_t at) const noexcept { return parts()[at]; }

    void clear() noexcept { used_ = 0; }

    membership_occupied_part& append() {
        if (used_ == rows_.size())
            rows_.emplace_back();
        auto& row = rows_[used_++];
        auto path = std::move(row.path);
        path.clear();
        row = {};
        row.path = std::move(path);
        return row;
    }

  private:
    [[nodiscard]] auto parts() const noexcept -> std::span<const membership_occupied_part> {
        return std::span{rows_}.first(used_);
    }

    std::vector<membership_occupied_part> rows_;
    std::size_t used_ = 0;
};

struct membership_cold_result {
    membership_cold_observation observation;
    membership_cold_column column;
    std::optional<membership_bound_context> prepared;
    bool context_available = false;

    void clear_selection() noexcept {
        if (observation.selected) {
            unused_path_.swap(observation.selected->path);
            unused_path_.clear();
            observation.selected.reset();
        }
    }

    membership_occupied_part& select_part() {
        if (!observation.selected)
            observation.selected.emplace().path.swap(unused_path_);
        return *observation.selected;
    }

  private:
    std::vector<std::string_view> unused_path_;
};

void identify_cold_part(const membership_cold_view& view, membership_occupied_part& part);

/// Results borrow the cold view and its acquisition, which must both outlive the result.
void query_cold_membership(const membership_cold_view& view, membership_frame_point presentation,
                           std::optional<exact_point> exact, std::span<const membership_bound_request> extra,
                           const membership_bound_context* shared, bool column, bool point_budget,
                           membership_cold_scratch& scratch, membership_cold_result& into,
                           membership_context_preparation preparation = {});
void query_cold_membership(const membership_cold_view&&, membership_frame_point, std::optional<exact_point>,
                           std::span<const membership_bound_request>, const membership_bound_context*, bool, bool,
                           membership_cold_scratch&, membership_cold_result&,
                           membership_context_preparation = {}) = delete;

[[nodiscard]] membership_cold_result
query_cold_membership(const membership_cold_view& view, membership_frame_point presentation,
                      std::optional<exact_point> exact = {}, std::span<const membership_bound_request> extra = {},
                      const membership_bound_context* shared = nullptr, bool column = false, bool point_budget = false,
                      membership_context_preparation preparation = {});
membership_cold_result query_cold_membership(const membership_cold_view&&, membership_frame_point,
                                             std::optional<exact_point> = {},
                                             std::span<const membership_bound_request> = {},
                                             const membership_bound_context* = nullptr, bool = false, bool = false,
                                             membership_context_preparation = {}) = delete;

} // namespace khaoz::worlddata::map
