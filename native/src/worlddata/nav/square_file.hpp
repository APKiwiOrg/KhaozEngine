#pragma once

#include "block_facts.hpp"

#include <span>

namespace khaoz::worlddata::nav {

inline constexpr uint32_t square_magic = 0x504e454bU; ///< KENP
inline constexpr uint16_t square_version = 1;
inline constexpr std::size_t square_bytes_limit = std::size_t{8} * 1024 * 1024;
inline constexpr std::size_t square_bodies_limit = 8;
/// Of the ground, and of the own columns of each body.
inline constexpr std::size_t square_surfaces_limit = std::size_t{1} << 19u;

/// The head up to its hash, the hash, and the sections before those of the bodies.
inline constexpr std::size_t hash_offset = 56;
inline constexpr std::size_t lengths_offset = hash_offset + sizeof(digest256);
inline constexpr std::size_t shared_sections = 3;
inline constexpr std::size_t body_sections = 3;
/// Beside the kind of a link, for a drop over continuous ground.
inline constexpr uint8_t link_terrain_bit = 0x80;

struct square_expected {
    int32_t x, z;
    column_frame frame;
    uint32_t rules;
    std::span<const body_identity> bodies;
};

[[nodiscard]] bool same_numbers(const khaoz_nav_body& a, const khaoz_nav_body& b) noexcept;
/// Writes the facts as they are. Throws piece_refused when the file would pass its limit.
[[nodiscard]] std::vector<std::byte> write_square(const square_facts& facts);
/// Checks the whole file before it gives any fact of it. Throws piece_refused.
[[nodiscard]] square_facts read_square(std::span<const std::byte> bytes, const square_expected& expected);
/// The hash that the head holds, over every other byte.
[[nodiscard]] digest256 square_hash(std::span<const std::byte> bytes);

/// Checks what the blocks say about each other, their digests and what the square relied on, and sets the landing
/// height of each link inside the square.
void settle_square(square_facts& facts);

} // namespace khaoz::worlddata::nav
