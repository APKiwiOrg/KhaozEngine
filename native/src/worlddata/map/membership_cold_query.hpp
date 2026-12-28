#pragma once

#include "membership_cold_scratch.hpp"

namespace khaoz::worlddata::map {

struct membership_cold_result {
    membership_cold_observation observation;
    std::vector<membership_occupied_part> column;
    std::optional<membership_bound_context> prepared;
    bool context_available = false;
};

/// Results borrow the cold view and its acquisition, which must both outlive the result.
void query_cold_membership(const membership_cold_view& view, membership_frame_point presentation,
                           std::optional<exact_point> exact, std::span<const membership_bound_request> extra,
                           const membership_bound_context* shared, bool column, bool point_budget,
                           membership_cold_scratch& scratch, membership_cold_result& into);
void query_cold_membership(const membership_cold_view&&, membership_frame_point, std::optional<exact_point>,
                           std::span<const membership_bound_request>, const membership_bound_context*, bool, bool,
                           membership_cold_scratch&, membership_cold_result&) = delete;

[[nodiscard]] membership_cold_result
query_cold_membership(const membership_cold_view& view, membership_frame_point presentation,
                      std::optional<exact_point> exact = {}, std::span<const membership_bound_request> extra = {},
                      const membership_bound_context* shared = nullptr, bool column = false, bool point_budget = false);
membership_cold_result query_cold_membership(const membership_cold_view&&, membership_frame_point,
                                             std::optional<exact_point> = {},
                                             std::span<const membership_bound_request> = {},
                                             const membership_bound_context* = nullptr, bool = false, bool = false) = delete;

} // namespace khaoz::worlddata::map
