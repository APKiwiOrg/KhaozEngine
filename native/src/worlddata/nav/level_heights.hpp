#pragma once

#include "level_columns.hpp"

namespace khaoz::worlddata::nav {

/// A stand in the column of the feet.
struct stand_here {
    uint8_t rank;
    uint32_t surface;
};

/// Whether feet rest on this stand of their column by the height at rest at their very point: nearer to it than to
/// every other stand there and to a floor from which the body has room up or down to it. False when a block lacks.
[[nodiscard]] bool feet_rest_on(level_columns& columns, direction column, khaoz_nav_vector feet,
                                stand_here stand) noexcept;

/// Whether any stand of a column lies within a step of the feet by that height. False when a block lacks.
[[nodiscard]] bool stand_within_step(level_columns& columns, direction column, khaoz_nav_vector feet) noexcept;

} // namespace khaoz::worlddata::nav
