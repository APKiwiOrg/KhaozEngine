#pragma once

#include "block_facts.hpp"

#include <optional>

namespace khaoz::worlddata::nav {

/// How many columns beside a stand, a step or a landing these bodies can touch, or nothing for one that is too wide.
[[nodiscard]] std::optional<int> footprint_reach(std::span<const body_identity> bodies, float cell_size) noexcept;

/// The blocks of other squares that the facts of this one were read from, by Z and X: those within the reach around it
/// and around the way of each link that leaves it, and those within twice the radius of its body around each drop.
[[nodiscard]] std::vector<block_place> relied_places(const square_facts& facts, int reach);

} // namespace khaoz::worlddata::nav
