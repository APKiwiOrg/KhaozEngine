#pragma once

#include "region.hpp"

#include <string>

namespace khaoz::worlddata::tiles {

[[nodiscard]] std::string encode_region_rows(const region_block& value);
} // namespace khaoz::worlddata::tiles
