#pragma once

#include "map_window_oracle.hpp"

#include "worlddata/map/effective_source_input.hpp"

#include <algorithm>
#include <optional>
#include <vector>

namespace map_window_oracle {

class authored_topology {
  public:
    authored_topology(const effective_source_input& source, const space_scope& scope) {
        for (const auto& entry : source.patches) {
            const auto patch = entry.patch->data();
            reads_.push_back({patch.key, surface_patch_status::present, entry.patch, entry.digest});
            for (const auto& record : patch.records) {
                const auto at = std::ranges::lower_bound(source.record_poses, record.id, ordinal_less{},
                                                         &effective_record_pose::id);
                const auto pose =
                    at != source.record_poses.end() && at->id == record.id ? std::optional(at->pose) : std::nullopt;
                records_.push_back({{record.id, patch.key}, pose});
            }
        }
        view_.scope = scope;
        view_.surfaces = source.surfaces;
        view_.reads = reads_;
        view_.records = records_;
        view_.has_effective_context = true;
        view_.lists_every_surface = true;
        view_.witness.complete = true;
        surfaces_ = order_surfaces(view_);
        view_.surfaces_by_id = surfaces_;
    }

    const map_effective_view& view() const { return view_; }

  private:
    std::vector<space_patch_read> reads_;
    std::vector<space_record_read> records_;
    std::vector<std::size_t> surfaces_;
    map_effective_view view_{};
};

} // namespace map_window_oracle
