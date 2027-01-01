#pragma once

#include "block_facts.hpp"

#include <optional>

namespace khaoz::worlddata::nav {

/// How many columns beside a place the widest body can touch.
struct body_reach {
    int stand; ///< Beside a stand, a step or a landing.
    int fall;  ///< Beside the way of a drop, which the bake proves over twice the radius.
};

/// Nothing for a body that is too wide.
[[nodiscard]] std::optional<body_reach> footprint_reach(std::span<const body_identity> bodies,
                                                        float cell_size) noexcept;

/// The blocks of other squares that the facts of this one were read from, by Z and X: those within the reach around it,
/// around the way of each link that leaves it and around the way of each drop.
[[nodiscard]] std::vector<block_place> relied_places(const square_facts& facts, body_reach reach);

} // namespace khaoz::worlddata::nav
