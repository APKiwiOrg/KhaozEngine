#pragma once

#include "folder_names.hpp"

#include <cstdint>
#include <optional>

namespace khaoz::worlddata::map {

/// Numbers of format 9 stay below this one, numbers that a square gives start here.
inline constexpr std::int64_t first_square_number = 4'503'599'627'370'496;
inline constexpr std::int32_t last_square_count = 0xFFFFF;
/// The numbers of format 9 that stand on one page.
inline constexpr std::int32_t page_numbers = 4096;
inline constexpr std::int64_t last_number_page = (first_square_number - 1) / page_numbers;

/// The square that has given a number, and how many it had given then.
struct square_number {
    square_place square;
    std::int32_t count;

    bool operator==(const square_number&) const = default;
};

/// Nothing for a count that a square cannot give.
[[nodiscard]] constexpr std::optional<std::int64_t> number_of(const square_number& given) noexcept {
    if (!square_in_range(given.square) || given.count < 1 || given.count > last_square_count)
        return std::nullopt;
    const auto x = std::int64_t{given.square.x} + 32768, z = std::int64_t{given.square.z} + 32768;
    return first_square_number + x * (std::int64_t{1} * 65536 * 1048576) + z * 1048576 + given.count;
}

/// Nothing for a number of format 9, and for one that no square can give.
[[nodiscard]] constexpr std::optional<square_number> given_by(std::int64_t number) noexcept {
    if (number < first_square_number || number >= 2 * first_square_number)
        return std::nullopt;
    const auto offset = number - first_square_number;
    const auto count = static_cast<std::int32_t>(offset % 1048576);
    if (count == 0)
        return std::nullopt;
    return square_number{{static_cast<std::int32_t>(offset / 1048576 / 65536 - 32768),
                          static_cast<std::int32_t>(offset / 1048576 % 65536 - 32768)},
                         count};
}

} // namespace khaoz::worlddata::map
