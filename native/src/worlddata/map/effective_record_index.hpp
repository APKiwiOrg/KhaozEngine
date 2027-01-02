#pragma once

#include "effective_source_geometry.hpp"

namespace khaoz::worlddata::map {

class effective_record_index {
  public:
    explicit effective_record_index(std::vector<effective_record_extent> records);

    [[nodiscard]] std::size_t size() const noexcept { return rows_.size(); }
    [[nodiscard]] std::vector<surface_incident_record> touching(patch_key_view anchor,
                                                                const membership_rect& extent) const;
    /// Every record that touches the extent, whatever patch stores it.
    [[nodiscard]] std::vector<surface_incident_record> over(const membership_rect& extent) const;

  private:
    struct node {
        membership_rect extent;
        std::size_t first;
        std::size_t last;
        std::size_t right = 0;
    };

    void build(std::size_t first, std::size_t last, bool by_x);
    template <typename Counts>
    std::vector<surface_incident_record> collect(const membership_rect& extent, const Counts& counts) const;

    std::vector<effective_record_extent> rows_;
    std::vector<node> nodes_;
};

} // namespace khaoz::worlddata::map
