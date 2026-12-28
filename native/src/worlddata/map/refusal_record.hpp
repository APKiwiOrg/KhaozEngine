#pragma once

#include "refusal.hpp"

#include <string>

namespace khaoz::worlddata::map {

/// The bytes of one refusal as khaoz_map.h lays them out.
[[nodiscard]] std::string refusal_record(const refusal& error);

} // namespace khaoz::worlddata::map
