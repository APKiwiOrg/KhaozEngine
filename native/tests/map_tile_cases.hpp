#pragma once

#include <cstdint>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map { struct map_tile_lists; }

namespace map_tile_cases {

[[nodiscard]] std::string input(bool document, std::string_view group, std::uint32_t index);

[[nodiscard]] std::string snapshot(const khaoz::worlddata::map::map_tile_lists& lists);

} // namespace map_tile_cases
