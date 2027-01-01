#pragma once

#include "membership_coordinates.hpp"
#include "scene_owners.hpp"
#include "space_effective_view.hpp"
#include "surface_patch.hpp"

#include <string_view>

namespace khaoz::worlddata::map {

class scene_generation;

/// What one window of a scene finds, told by the rule of the last search before the scene reads anything.
class scene_ground_search {
  public:
    /// Windows of plants are placed: they search the patches of the scene, and not the map.
    scene_ground_search(const scene_generation& source, const space_scope& window, bool placed);

    [[nodiscard]] const membership_rect& extent() const noexcept { return extent_; }
    [[nodiscard]] bool includes_paint() const noexcept;
    /// The box in which the index of the scene knows all that the window finds.
    [[nodiscard]] scene_box box() const noexcept;
    [[nodiscard]] bool finds(const scene_resource& row);

  private:
    [[nodiscard]] const surface_slot_rect& cells(std::string_view surface);

    const scene_generation& source_;
    const space_scope& window_;
    bool placed_;
    membership_rect extent_{};
    scene_box own_{};
    // Only the last floor is remembered, because nobody would pay for a table of all floors beside the window.
    std::string_view floor_;
    surface_slot_rect cells_{};
};

} // namespace khaoz::worlddata::map
