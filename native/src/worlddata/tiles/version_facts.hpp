#pragma once

#include "admission.hpp"

#include <cstdint>
#include <optional>
#include <set>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::tiles {

/// The bits that a version remembers once they are proved. A failed proof leaves its bit clear and runs again.
namespace version_fact {
inline constexpr std::uint32_t complete = 1;
inline constexpr std::uint32_t readable = 2;
inline constexpr std::uint32_t compact = 4;
inline constexpr std::uint32_t wide = 8;
inline constexpr std::uint32_t consistent = 16;
} // namespace version_fact

/// Stored while some region body holds a stray object.
struct stray_objects {
    bool operator==(const stray_objects&) const = default;
};

/// Whether an object of the body stands in another region. An empty slot does not.
[[nodiscard]] bool holds_stray(const region_block& body) noexcept;

/// The same for any stored body, apart from the region keys that a writer is about to replace.
[[nodiscard]] bool stores_stray(const version& snapshot, const std::set<block_key>& replaced);

/// Whether every region body holds every plane of the world, with no short layer and no empty object slot. When it does
/// not, a caller checks the regions it needs one by one.
[[nodiscard]] bool is_readable(const version& snapshot);

/// Whether the tile size, the footprints and the decks are small enough that only the regions around an object can
/// carry the ground under it or its decks. Nothing without a selected catalog.
[[nodiscard]] std::optional<bool> is_compact(const fp::FpScope& scope, const version& snapshot);

/// The first block in key order that contradicts the membership, the order or the objects of a complete version, or the
/// state block when it is missing. No writer publishes one, so it finds only a version that was drafted by hand.
[[nodiscard]] std::optional<block_key> first_mismatch(const version& snapshot);

} // namespace khaoz::worlddata::tiles
