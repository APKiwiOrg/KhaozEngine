#include "map_window_oracle_sweep.hpp"

#include "map_window_oracle_content.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <iomanip>

namespace map_window_oracle {

void count_window(const comparison& answer, sweep_counts& counts, std::chrono::steady_clock::time_point start) {
    ++counts.windows;
    if (answer.narrow_reference_corrupt) {
        ++counts.corrupt_references;
        MESSAGE(answer.description);
    }
    if (!answer.unread_wall.empty()) {
        ++counts.unread_walls;
        MESSAGE(answer.unread_wall);
    }
    counts.maximum_roundoff.position =
        std::max({counts.maximum_roundoff.position, answer.cut.area_roundoff, answer.paint.used.position});
    counts.maximum_roundoff.height = std::max(counts.maximum_roundoff.height, answer.paint.used.height);
    if ((answer.result == outcome::equal || answer.result == outcome::paint_outside) && answer.whole_problem.empty()) {
        ++counts.compared_windows;
        if (answer.compared[compared_kind::walls] != 0 || answer.compared[compared_kind::links] != 0)
            ++counts.wall_or_stair_windows;
        add_compared(counts.compared, answer.compared);
    }
    if (answer.cut.measured) {
        ++counts.cut_windows;
        if (answer.cut.narrow_triangles != 0 && answer.cut.whole_triangles != 0)
            ++counts.nonempty_cuts;
    }
    if (!answer.whole_problem.empty()) {
        auto& problem = counts.whole_problems[answer.whole_problem];
        ++problem.windows;
        if (answer.result == outcome::whole_refusal)
            ++problem.matching_windows;
        if (problem.last_map != counts.maps) {
            problem.last_map = counts.maps;
            ++problem.maps;
            MESSAGE("whole answer " << answer.whole_problem << " at map " << counts.maps << ' ' << answer.description);
        }
    }
    switch (answer.result) {
    case outcome::equal:
        if (answer.unread_wall.empty())
            ++counts.equal;
        break;
    case outcome::narrow_limit:
        if (counts.limited++ == 0)
            counts.first_limit = answer.description;
        break;
    case outcome::rim_only:
        if (counts.rim_only++ == 0)
            counts.first_rim_only = answer.description;
        break;
    case outcome::paint_outside:
        counts.paint_pieces.cut += answer.paint.cut;
        counts.paint_pieces.touch += answer.paint.touch;
        counts.paint_pieces.held_without_triangles += answer.paint.held_without_triangles;
        counts.paint_pieces.unpacked += answer.paint.unpacked;
        counts.paint_pieces.separated += answer.paint.separated;
        counts.paint_pieces.rounded_plain += answer.paint.rounded_plain;
        if (counts.paint_outside++ == 0)
            counts.first_paint_outside = answer.description;
        break;
    case outcome::whole_refusal:
        break;
    case outcome::difference:
        if (counts.first_difference.empty()) {
            counts.first_difference_map = counts.maps;
            counts.first_difference_time = std::chrono::steady_clock::now() - start;
            counts.first_difference = answer.description;
            MESSAGE("first difference at map " << counts.first_difference_map << " seconds="
                                               << counts.first_difference_time.count() << " " << answer.description);
        }
        break;
    }
}

void report_sweep_refusals(std::string_view family, const sweep_counts& counts) {
    std::size_t matching = 0;
    for (const auto& [reason, seen] : counts.whole_problems) {
        if (seen.matching_windows != 0) {
            matching += seen.matching_windows;
            const auto share = 100.0 * static_cast<double>(seen.matching_windows) / static_cast<double>(counts.windows);
            MESSAGE(family << " matching refusal " << reason << " windows=" << seen.matching_windows << '/'
                           << counts.windows << " share=" << std::fixed << std::setprecision(1) << share << '%');
        }
        if (seen.matching_windows != seen.windows)
            MESSAGE(family << " whole refusal " << reason
                           << " differing windows=" << seen.windows - seen.matching_windows);
    }
    if (matching > counts.windows / 10)
        MESSAGE(family << " matching refusals exceed 10%: " << matching << '/' << counts.windows);
}

} // namespace map_window_oracle
