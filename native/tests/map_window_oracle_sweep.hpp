#pragma once

#include "map_window_oracle.hpp"

#include <chrono>
#include <cstddef>
#include <map>
#include <span>
#include <string>
#include <string_view>

namespace map_window_oracle {

struct whole_problem_counts {
    std::size_t maps{};
    std::size_t windows{};
    std::size_t last_map{};
    std::size_t matching_windows{};
};

struct sweep_counts {
    std::size_t maps{};
    std::size_t windows{};
    std::size_t equal{};
    std::size_t compared_windows{};
    std::size_t refused_windows{};
    std::size_t partly_compared_windows{};
    std::size_t wall_or_stair_windows{};
    std::size_t corrupt_references{};
    std::size_t limited{};
    std::size_t short_limits{};
    std::size_t rim_only{};
    std::size_t unread_walls{};
    std::size_t paint_outside{};
    std::size_t cut_windows{};
    std::size_t nonempty_cuts{};
    compared_content compared;
    outside_paint_pieces paint_pieces{};
    paint_roundoff maximum_roundoff{};
    std::size_t first_difference_map{};
    std::chrono::duration<double> first_difference_time{};
    std::map<std::string, whole_problem_counts> whole_problems;
    std::string first_limit;
    std::string first_short_limit;
    std::string first_rim_only;
    std::string first_paint_outside;
    std::string first_difference;
};

void count_window(const comparison& answer, const scene_scope& scope, sweep_counts& counts,
                  std::chrono::steady_clock::time_point start);
void report_sweep_refusals(std::string_view family, const sweep_counts& counts);

/// Every refusal that both answers share, with its windows, or an empty text.
[[nodiscard]] std::string shared_refusals(std::span<const sweep_counts> families);

} // namespace map_window_oracle
