#pragma once

#include "membership_byte_sizes.hpp"

namespace khaoz::worlddata::map::water_query_bytes {

using membership_byte_sizes::release_container_layout;
inline constexpr std::size_t limb = 8;
inline constexpr std::size_t cover = 24;
inline constexpr std::size_t candidate = 16;
inline constexpr std::size_t index_node = 80;
inline constexpr std::size_t rank = 4;
inline constexpr std::size_t index = 112;
inline constexpr std::size_t map_links = 32;
inline constexpr std::size_t text = 32;
inline constexpr std::size_t spatial_index = 128;
inline constexpr std::size_t digest_text = 80;
inline constexpr std::size_t compiled = 136;
inline constexpr std::size_t fragment = 104;
inline constexpr std::size_t fragment_counts = 24;
inline constexpr std::size_t region = 56;
inline constexpr std::size_t contour = 160;
inline constexpr std::size_t wide_point = 80;
inline constexpr std::size_t polygon = 24;
inline constexpr std::size_t triangle = 144;
inline constexpr std::size_t narrow_point = 32;
inline constexpr std::size_t convex_part = 176;
inline constexpr std::size_t domain_piece = 192;
inline constexpr std::size_t query = 384;
inline constexpr std::size_t entry = 512;

constexpr std::size_t text_payload(std::size_t length) noexcept { return length == 0 ? 0 : (length / 16 + 1) * 16; }

} // namespace khaoz::worlddata::map::water_query_bytes
