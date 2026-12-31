#pragma once

#include "map.hpp"

namespace khaoz::worlddata::nav {

/// The order of two links that leave one cell: by kind, then target Z, X and height. No layer number decides it.
[[nodiscard]] bool precedes(const map& owner, const khaoz_nav_link& first, const khaoz_nav_link& second) noexcept;

} // namespace khaoz::worlddata::nav
