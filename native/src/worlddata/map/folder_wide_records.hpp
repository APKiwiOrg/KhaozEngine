#pragma once

#include "folder_areas.hpp"

#include <cstdint>
#include <optional>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

/// Up to so many squares a record needs no word. Each of them has a row for it.
inline constexpr std::uint64_t max_quiet_record_squares = 256;

/// A record whose box touches so many squares that whoever saves the map should hear of it. The map is good.
struct wide_record {
    std::string id;
    std::uint64_t squares;
    /// The two corners that are the farthest from each other.
    square_place first;
    square_place last;
};

/// What a save and the converter say about a record, or nothing for one that is small enough. The name is the exact
/// bytes of its quoted text.
[[nodiscard]] std::optional<wide_record> wide_record_of(std::string_view id, const reach_area& area);
/// The warning for a person, in one line.
[[nodiscard]] std::string describe(const wide_record& record);

} // namespace khaoz::worlddata::map
