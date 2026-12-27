#pragma once

#include "region.hpp"

namespace khaoz::worlddata::tiles {

[[nodiscard]] std::string encode_region_rows(const region_block& value);
/// Whether both bodies have the same rows, apart from the generation. It throws for a body that has none.
} // namespace khaoz::worlddata::tiles
