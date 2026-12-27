#pragma once

#include <cstdint>
#include <string>
#include <string_view>

namespace map_tile_cases {

[[nodiscard]] std::string input(bool document, std::string_view group, std::uint32_t index);

} // namespace map_tile_cases
