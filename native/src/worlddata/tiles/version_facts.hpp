#pragma once

#include "admission.hpp"
#include "catalog.hpp"

#include <cstdint>
#include <optional>
#include <set>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::tiles {

struct product_view;

/// The bits that a version remembers once they are proved. A failed proof leaves its bit clear and runs again.
namespace version_fact {
inline constexpr std::uint32_t complete = 1;
inline constexpr std::uint32_t readable = 2;
inline constexpr std::uint32_t compact = 4;
inline constexpr std::uint32_t wide = 8;
inline constexpr std::uint32_t consistent = 16;
inline constexpr std::uint32_t cover_compact = 32;
inline constexpr std::uint32_t cover_wide = 64;
inline constexpr std::uint32_t foliage_sound = 128;
inline constexpr std::uint32_t interiors_sound = 256;
/// Every row came from a writer that checked it. Only such a writer passes it on.
inline constexpr std::uint32_t checked_rows = 512;
} // namespace version_fact

inline constexpr std::uint32_t stray_candidate = 1;
inline constexpr std::uint32_t interior_candidate = 2;

[[nodiscard]] std::uint32_t handover_candidates(const region_block& body) noexcept;

/// Whether a tile size is from 0.001 to 1,000 metres, which every bound below assumes.
[[nodiscard]] bool is_bounded_tile(float metres) noexcept;

/// Stored while some region body holds a stray object.
struct stray_objects {
    bool operator==(const stray_objects&) const = default;
};

/// Whether an object of the body stands in another region.
[[nodiscard]] bool holds_stray(const region_block& body) noexcept;

/// The same for any stored body, apart from the region keys that a writer is about to replace.
[[nodiscard]] bool stores_stray(const version& snapshot, const std::set<block_key>& replaced);

/// Whether every region body holds every plane of the world, with no short layer. When it does not, a caller
/// checks the regions it needs one by one.
[[nodiscard]] bool is_readable(const version& snapshot);

/// The first region by key with a value that the interiors of the world cannot use, for a view with its catalog.
[[nodiscard]] std::optional<block_key> first_without_interiors(const product_view& view);

/// The longest side of any archetype in tiles, whichever way it turns.
[[nodiscard]] std::int64_t longest_side(const catalog_data& rows) noexcept;

/// Whether the tile size, the footprints and the decks are small enough that only the regions around an object can
/// carry the ground under it or its decks. Nothing without a selected catalog.
[[nodiscard]] std::optional<bool> is_compact(const fp::FpScope& scope, const version& snapshot);

/// Whether no object outside the ring of a region can take cover from it. Nothing without a selected catalog.
[[nodiscard]] std::optional<bool> is_cover_compact(const fp::FpScope& scope, const version& snapshot);

/// Whether the order of the residents names a region twice.
[[nodiscard]] bool order_has_repeats(const version& snapshot);

/// The first block in key order that contradicts the membership, the order or the objects of a complete version, or the
/// state block when it is missing. No writer publishes one, so it finds only a version that was drafted by hand.
[[nodiscard]] std::optional<block_key> first_mismatch(const version& snapshot);

} // namespace khaoz::worlddata::tiles
