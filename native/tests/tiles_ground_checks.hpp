#pragma once

#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>

namespace khaoz::test {

/// Row-major index of a tile within its region.
constexpr std::size_t tile_index(std::size_t x, std::size_t z) { return z * 64 + x; }

using position_words = std::array<std::uint32_t, 3>;

/// The bits of a position, from the kernel or from its C record.
template <class Position> position_words raw_position(const Position& at) {
    return {std::bit_cast<std::uint32_t>(at.x), std::bit_cast<std::uint32_t>(at.y), std::bit_cast<std::uint32_t>(at.z)};
}

} // namespace khaoz::test
