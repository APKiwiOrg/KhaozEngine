#pragma once

#include "canonical_text.hpp"
#include "folder_names.hpp"
#include "folder_rows.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <set>
#include <span>
#include <string>
#include <string_view>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::map {

/// What a square keeps a digest of, in the order of the format.
enum class square_kind : std::uint8_t { ground, solid, water, rooms, looks, plants, paint, lights, game };

inline constexpr std::array<std::string_view, 9> square_kind_names{"ground", "solid", "water",  "rooms", "looks",
                                                                   "plants", "paint", "lights", "game"};

/// The digest of each kind as 32 hex digits, or nothing for a kind that the square has no row of.
using square_digests = std::array<std::optional<std::string>, square_kind_names.size()>;

/// A digest that stands at a square or at a region.
struct placed_digest {
    square_place place;
    std::string_view digest;
};

/// The first 16 bytes of a digest, which only say whether something changed.
[[nodiscard]] std::string short_hex(const digest256& digest);

/// The bytes of a digest that one of these functions has given as hex digits.
template <typename Digest> [[nodiscard]] Digest digest_bytes(std::string_view hex) noexcept {
    const auto value = [](char digit) { return static_cast<unsigned>(digit <= '9' ? digit - '0' : digit - 'a' + 10); };
    Digest digest{};
    for (std::size_t at = 0; at < digest.size(); ++at)
        digest[at] = static_cast<std::byte>(value(hex[2 * at]) << 4U | value(hex[2 * at + 1]));
    return digest;
}

/// The floors, as the exact bytes of their ids, whose patches only paint another floor.
using paint_floors = std::set<std::string_view>;
[[nodiscard]] paint_floors paint_floors_of(std::span<const std::string_view> surfaces);

[[nodiscard]] square_digests digest_square_kinds(const fp::FpScope& scope, const square_rows& square,
                                                 const paint_floors& paint);
[[nodiscard]] std::string square_digest(const fp::FpScope& scope, square_place place, const square_digests& kinds);
[[nodiscard]] std::string region_digest(const fp::FpScope& scope, square_place region,
                                        std::span<const placed_digest> squares);
[[nodiscard]] std::string world_digest(const fp::FpScope& scope, std::string_view settings,
                                       std::span<const placed_digest> regions);
/// The plants that a window can read, by the squares that hold their density.
[[nodiscard]] std::string foliage_authored_digest(const fp::FpScope& scope, std::string_view settings,
                                                  std::span<const placed_digest> squares);

/// The settings of a map without what a new object or another file form changes.
[[nodiscard]] std::string settings_digest(const fp::FpScope& scope, const canonical_object& settings);
[[nodiscard]] std::string walk_settings_digest(const fp::FpScope& scope, const canonical_object& settings);
[[nodiscard]] digest256 surface_settings_digest(const fp::FpScope& scope, std::string_view surface);

} // namespace khaoz::worlddata::map
