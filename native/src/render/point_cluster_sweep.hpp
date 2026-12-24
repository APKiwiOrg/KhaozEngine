#pragma once

#include "point_cluster_ranges.hpp"

#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render {

// Visits the clusters inside the candidates' ranges, each with the candidates of its row in their order.
class point_cluster_sweep {
  public:
    // A visit that returns false ends the walk.
    template <typename Candidate, typename Visit> bool run(std::span<const Candidate> candidates, const Visit& visit) {
        point_cluster_span slices;
        for (const auto& candidate : candidates)
            slices.include(candidate.range.z);
        for (int z = slices.first; z <= slices.last; ++z) {
            slice_.clear();
            point_cluster_span rows;
            for (std::size_t i = 0; i < candidates.size(); ++i) {
                const auto& range = candidates[i].range;
                if (!range.z.contains(z))
                    continue;
                slice_.push_back(static_cast<uint32_t>(i));
                rows.include(range.y);
            }
            for (int y = rows.first; y <= rows.last; ++y) {
                row_.clear();
                point_cluster_span columns;
                for (const auto entry : slice_) {
                    const auto& range = candidates[entry].range;
                    if (!range.y.contains(y))
                        continue;
                    row_.push_back(entry);
                    columns.include(range.x);
                }
                for (int x = columns.first; x <= columns.last; ++x) {
                    if (!visit(point_cluster_cell{x, y, z}, std::span<const uint32_t>{row_}))
                        return false;
                }
            }
        }
        return true;
    }

  private:
    std::vector<uint32_t> slice_;
    std::vector<uint32_t> row_;
};

} // namespace khaoz::render
