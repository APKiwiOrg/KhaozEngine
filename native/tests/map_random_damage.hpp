#pragma once

#include "map_random_rows.hpp"

#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <utility>

namespace map_random {

enum class damage_answer : std::uint8_t {
    dead_name,
    duplicate_marker,
    stranded_seat,
    resting_transfer,
    resting_transform,
    retired_attachment,
    off_ground,
    overlapping_rooms
};

struct damaged_map {
    std::string document;
    std::string_view edit;
    std::string_view target_kind;
    std::string target;
    damage_answer expected;
    std::optional<std::pair<int, int>> probe;
    bool legacy_accepts_dead_name;
    bool legacy_control;
};

[[nodiscard]] damaged_map damage(row document, std::uint64_t seed);

} // namespace map_random
