#pragma once

#include "map_random_world.hpp"

#include <cstddef>
#include <cstdint>

namespace map_random {

[[nodiscard]] std::size_t planned_edits(std::uint64_t seed);
[[nodiscard]] map_edit planned_edit(row& document, std::uint64_t seed, std::size_t edit);

} // namespace map_random
