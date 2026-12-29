#pragma once

#include "map_plant_ground_case.hpp"

#include <vector>

namespace map_plant_tests {

struct clearance_theme {
    std::string_view name;
    ground_theme ground;
    bool posed = false;
};

inline constexpr std::array<clearance_theme, 6> clearance_themes{{{"plain", ground_theme::plain},
                                                                  {"layered", ground_theme::layered},
                                                                  {"spaces", ground_theme::spaces},
                                                                  {"posed-plain", ground_theme::plain, true},
                                                                  {"posed-layered", ground_theme::layered, true},
                                                                  {"posed-spaces", ground_theme::spaces, true}}};

/// A ground chunk with blockers, rules and masks, as the managed driver makes it from the same seed.
class clearance_case {
  public:
    clearance_case(int theme, int index);
    clearance_case(const clearance_case&) = delete;

    ground_case ground;

  private:
    std::vector<map::plant_blocker> blockers_;
    std::vector<std::optional<map::plant_owner>> mask_owners_;
};

} // namespace map_plant_tests
