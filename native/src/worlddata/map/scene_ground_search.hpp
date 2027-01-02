#pragma once

#include "membership_coordinates.hpp"
#include "scene_owners.hpp"
#include "scene_spatial_index.hpp"
#include "space_effective_view.hpp"
#include "surface_patch.hpp"

#include <string_view>

namespace khaoz::worlddata::map {

class scene_source;

/// What one window of a scene finds, told by the rule of the last search before the scene reads anything.
class scene_ground_search {
  public:
    /// Windows of plants are placed: they search the patches of the scene, and not the map.
    scene_ground_search(const scene_source& source, const space_scope& window, bool placed);

    [[nodiscard]] const membership_rect& extent() const noexcept { return extent_; }
    [[nodiscard]] const scene_box& own_box() const noexcept { return own_; }
    [[nodiscard]] bool placed() const noexcept { return placed_; }
    [[nodiscard]] bool includes_paint() const noexcept;
    /// The box in which an index knows all that the window finds, when no floor is searched further than this.
    [[nodiscard]] scene_box box(double search_reach, bool posed_floors) const noexcept;
    [[nodiscard]] bool finds(const scene_resource& row) const;
    /// The same rule for an index. It lives as long as this.
    [[nodiscard]] scene_row_filter filter() const noexcept;

  private:
    [[nodiscard]] const surface_slot_rect& cells(std::string_view surface) const;

    const scene_source& source_;
    const space_scope& window_;
    bool placed_;
    membership_rect extent_{};
    scene_box own_{};
    // Only the last floor is remembered, because nobody would pay for a table of all floors beside the window.
    mutable std::string_view floor_;
    mutable surface_slot_rect cells_{};
};

} // namespace khaoz::worlddata::map
