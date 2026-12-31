#pragma once

#include "level_columns.hpp"

namespace khaoz::worlddata::nav {

/// A stand in the column of the feet.
struct stand_here {
    uint8_t rank;
    uint32_t surface;
};

/// The height of a level that is followed to a column.
struct level_height {
    float in_middle;                 ///< At rest on its last stand.
    std::optional<stand_here> stand; ///< That stand when it is in the column itself.
};

/// Whether feet in a column, or in none beyond the edge, are on a level by their height: nearer to it than to every
/// other stand there and to a floor from which the body has room up or down to the level. False when a block lacks.
[[nodiscard]] bool feet_at_level(level_columns& columns, std::optional<direction> column, khaoz_nav_vector feet,
                                 level_height level) noexcept;

} // namespace khaoz::worlddata::nav
