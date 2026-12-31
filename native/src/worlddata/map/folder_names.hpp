#pragma once

#include <compare>
#include <cstdint>
#include <optional>
#include <string>

namespace khaoz::worlddata::map {

/// The place of a square or of a region, each counted in its own size.
struct square_place {
    std::int32_t x;
    std::int32_t z;

    bool operator==(const square_place&) const = default;
};

/// The order of the pages: z first, then x.
[[nodiscard]] constexpr std::strong_ordering place_order(square_place a, square_place b) noexcept {
    const auto by_z = a.z <=> b.z;
    return by_z != 0 ? by_z : a.x <=> b.x;
}

inline constexpr std::int32_t square_metres = 64;
inline constexpr std::int32_t region_squares = 8;

[[nodiscard]] constexpr bool square_in_range(square_place square) noexcept {
    return square.x >= -32768 && square.x <= 32767 && square.z >= -32768 && square.z <= 32767;
}
[[nodiscard]] constexpr bool region_in_range(square_place region) noexcept {
    return region.x >= -4096 && region.x <= 4095 && region.z >= -4096 && region.z <= 4095;
}
/// Rounds down, never toward zero.
[[nodiscard]] constexpr square_place region_of(square_place square) noexcept {
    const auto down = [](std::int32_t at) { return at / region_squares - (at % region_squares < 0 ? 1 : 0); };
    return {down(square.x), down(square.z)};
}

enum class folder_kind : std::uint8_t {
    settings,
    world,
    models,
    things,
    ground,
    plants,
    region,
    reach,
    places,
    region_numbers,
    ids,
    numbers
};

/// One file of a map folder. Its name is made from whole numbers alone.
struct folder_file {
    folder_kind kind;
    square_place place{};
    /// The number of a plant layer or of a numbered page.
    std::int64_t n = 0;

    bool operator==(const folder_file&) const = default;
};

/// The most bytes that a file of this kind may have.
[[nodiscard]] std::uint64_t folder_limit(folder_kind kind) noexcept;
/// The path inside the folder with `/` between its parts. Nothing when a number is outside its range.
[[nodiscard]] std::optional<std::string> folder_path(const folder_file& file);

} // namespace khaoz::worlddata::map
