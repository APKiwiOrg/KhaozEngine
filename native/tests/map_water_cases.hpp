#pragma once

#include <cstdint>
#include <string>
#include <string_view>

namespace map_water_cases {

[[nodiscard]] std::string input(std::string_view kind, std::uint32_t index);

} // namespace map_water_cases
