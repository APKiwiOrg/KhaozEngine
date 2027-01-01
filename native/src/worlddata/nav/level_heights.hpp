#pragma once

#include "level_columns.hpp"

namespace khaoz::worlddata::nav {

/// A stand in the column of the feet.
struct stand_here {
    uint8_t rank;
    uint32_t surface;
};

enum class level_answer : uint8_t {
    no = KHAOZ_NAV_VERDICT_NO,
    yes = KHAOZ_NAV_VERDICT_YES,
    unsure = KHAOZ_NAV_VERDICT_UNSURE ///< Nothing in the column of the feet says it.
};

/// Whether feet rest on this stand and nowhere else in their column. No when a block lacks.
[[nodiscard]] level_answer rests_on(level_columns& columns, direction column, khaoz_nav_vector feet,
                                    stand_here stand) noexcept;

/// Whether any stand of a column lies within a step of the feet by that height. False when a block lacks.
[[nodiscard]] bool stand_within_step(level_columns& columns, direction column, khaoz_nav_vector feet) noexcept;

} // namespace khaoz::worlddata::nav
