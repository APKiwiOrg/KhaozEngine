#pragma once

#include "membership_occupied.hpp"

#include <array>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct water_column_overlap {
    std::array<std::string_view, 2> owners;
};

using water_column_result = std::variant<std::vector<membership_occupied_part>, water_column_overlap>;

[[nodiscard]] water_column_result water_column_parts(std::span<const membership_occupied_part> raw);

} // namespace khaoz::worlddata::map
