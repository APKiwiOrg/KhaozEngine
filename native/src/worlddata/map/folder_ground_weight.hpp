#pragma once

#include <cstdint>
#include <span>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

/// The floor that takes the most of the ground of a square, and the bytes of the paint that leads to it.
struct heaviest_floor {
    std::string name;
    std::uint64_t floor_bytes = 0;
    std::uint64_t paint_bytes = 0;
};

/// The patches and the floors of one square, as the exact bytes of their rows.
struct ground_texts {
    /// At least one.
    std::span<const std::string_view> patches;
    std::span<const std::string_view> floors;
};

[[nodiscard]] heaviest_floor find_heaviest_floor(const ground_texts& ground);

} // namespace khaoz::worlddata::map
