#pragma once

#include "level_columns.hpp"

namespace khaoz::worlddata::nav {

/// The way between two waypoints that a body follows. Its level is the one where it ends.
struct route_leg {
    std::optional<node> from; ///< Nothing on the way to the first waypoint.
    ground_point begin;       ///< Where that way began.
    node to;
    bool new_level; ///< The way leaves the level of the stand where it begins.
};

/// The stand whose height at rest is nearest to the feet, in their column. Nothing also when its block is lacking.
[[nodiscard]] std::optional<node> stand_under(level_columns& columns, khaoz_nav_vector feet) noexcept;

enum class level_answer : uint8_t {
    no = KHAOZ_NAV_VERDICT_NO,
    yes = KHAOZ_NAV_VERDICT_YES,
    unsure = KHAOZ_NAV_VERDICT_UNSURE ///< Nothing in the column of the feet says it.
};

/// Whether a body is on the level of its leg by one of the ways to its feet. Never yes by a way that lacks a block.
[[nodiscard]] level_answer on_leg_level(level_columns& columns, const route_leg& leg, khaoz_nav_vector feet) noexcept;

} // namespace khaoz::worlddata::nav
