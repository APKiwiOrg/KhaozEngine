#pragma once

#include "membership_cold_scratch.hpp"

namespace khaoz::worlddata::map {

struct membership_cold_result {
    membership_cold_observation observation;
    std::vector<membership_occupied_part> column;
    std::optional<membership_bound_context> prepared;
    bool context_available = false;
};

/// One question into a result and a workspace the caller keeps. `shared` may be `into`'s own prepared context.
void query_cold_membership(const membership_cold_view& view, membership_frame_point presentation,
                           std::optional<exact_point> exact, std::span<const membership_bound_request> extra,
                           const membership_bound_context* shared, bool column, bool point_budget,
                           membership_cold_scratch& scratch, membership_cold_result& into);

[[nodiscard]] membership_cold_result
query_cold_membership(const membership_cold_view& view, membership_frame_point presentation,
                      std::optional<exact_point> exact = {}, std::span<const membership_bound_request> extra = {},
                      const membership_bound_context* shared = nullptr, bool column = false, bool point_budget = false);

} // namespace khaoz::worlddata::map
