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

/// Whether feet rest on this stand of their column by the height at rest at their very point: nearer to it than to
/// every other stand there, and than to anywhere else that the body could be. Unsure when only the slope of another
/// floor, which no stand tells, keeps it from a yes. No when a block lacks.
[[nodiscard]] level_answer rests_on(level_columns& columns, direction column, khaoz_nav_vector feet,
                                    stand_here stand) noexcept;

/// Whether any stand of a column lies within a step of the feet by that height. False when a block lacks.
[[nodiscard]] bool stand_within_step(level_columns& columns, direction column, khaoz_nav_vector feet) noexcept;

} // namespace khaoz::worlddata::nav
